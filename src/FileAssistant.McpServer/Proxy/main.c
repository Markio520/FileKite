#include <windows.h>
#include <aclapi.h>
#include <bcrypt.h>
#include <sddl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <stdio.h>

// Match ProfileTransport's scope and handshake, including already running managed hosts.
#define CAP 32768
static wchar_t profile[CAP], pipeName[128];
static TOKEN_USER *user;
static DWORD session;

static BOOL endpoint(int argc, wchar_t **argv) {
    wchar_t *path = NULL;
    if (argc == 3 && !wcscmp(argv[1], L"--profile") && *argv[2]) path = argv[2];
    else if (argc == 1) {
        path = _wgetenv(L"FILEASSISTANT_PROFILE_DIRECTORY");
        if (!path || !(PathIsUNCW(path) || (PathGetDriveNumberW(path) >= 0 && (path[2] == '\\' || path[2] == '/')))) {
            path = calloc(CAP, sizeof(wchar_t));
            if (!path || FAILED(SHGetFolderPathW(NULL, CSIDL_LOCAL_APPDATA, NULL, 0, path))) return FALSE;
#ifdef SHARED_INDEX_TRIAL
            wcscat(path, L"\\FileAssistant-IndexTrial");
#else
            wcscat(path, L"\\FileAssistant");
#endif
        }
    } else return FALSE;
    DWORD n = GetFullPathNameW(path, CAP, profile, NULL);
    if (!n || n >= CAP || wcschr(profile, '"')) return FALSE;
    if (profile[n-1] == '\\' && !PathIsRootW(profile)) profile[--n] = 0;

    HANDLE token;
    DWORD size;
    LPWSTR sid;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &session) ||
        !OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return FALSE;
    user = malloc(sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE);
    if (!user || !GetTokenInformation(token, TokenUser, user, sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE, &size)
        || !ConvertSidToStringSidW(user->User.Sid, &sid)) return FALSE;
    CloseHandle(token);
    wchar_t *key = calloc(CAP + 256, sizeof(wchar_t));
    if (!key) return FALSE;
    int offset = swprintf(key, 256, L"%ls|%lu|", sid, session);
    LocalFree(sid);
    if (offset < 0 || !LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, profile, -1,
        key + offset, CAP, NULL, NULL, 0)) return FALSE;
    BYTE *utf8 = malloc(4 * (CAP + 256)), hash[32];
    if (!utf8) return FALSE;
    int bytes = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, key, -1, (char*)utf8, 4 * (CAP + 256), NULL, NULL);
    if (!bytes || BCryptHash(BCRYPT_SHA256_ALG_HANDLE, NULL, 0, utf8, bytes-1, hash, sizeof(hash))) return FALSE;
    free(key);
    free(utf8);
    wcscpy(pipeName, L"\\\\.\\pipe\\FileKite.Workbench.");
    for (int i = 0; i < 32; i++) swprintf(pipeName + wcslen(pipeName), 3, L"%02X", hash[i]);
    return TRUE;
}

static HANDLE startHost(void) {
    wchar_t *exe = calloc(CAP, sizeof(wchar_t)), *cmd = calloc(CAP, sizeof(wchar_t));
    const wchar_t *host = L"FileKite.McpHost.exe";
    if (!exe || !cmd || GetModuleFileNameW(NULL, exe, CAP) >= CAP) return NULL;
    wchar_t *leaf = wcsrchr(exe, '\\');
    if (!leaf || leaf - exe + 1 + wcslen(host) >= CAP) return NULL;
    wcscpy(leaf+1, host);
    if (swprintf(cmd, CAP, L"\"%ls\" --listen \"%ls%ls\"", exe, profile,
        profile[wcslen(profile)-1] == '\\' ? L"\\" : L"") < 0) return NULL;
    STARTUPINFOW startup = { .cb = sizeof(startup) };
    PROCESS_INFORMATION child;
    // Inheriting even one stdio handle here would delay EOF for other clients.
    if (!CreateProcessW(exe, cmd, NULL, NULL, FALSE, DETACHED_PROCESS, NULL, NULL, &startup, &child)) return NULL;
    CloseHandle(child.hThread);
    free(exe);
    free(cmd);
    return child.hProcess;
}

static BOOL authenticate(HANDLE pipe) {
    PSID owner;
    DWORD serverSession;
    PSECURITY_DESCRIPTOR sd;
    if (!GetNamedPipeServerSessionId(pipe, &serverSession) || serverSession != session ||
        GetSecurityInfo(pipe, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION, &owner, NULL, NULL, NULL, &sd)) return FALSE;
    BOOL match = owner && EqualSid(owner, user->User.Sid);
    LocalFree(sd);
    return match;
}

// Both directions use independent overlapped operations. A blocked read must never
// hold up cancellation notifications travelling in the other direction.
static DWORD transfer(HANDLE pipe, BOOL send, void *data, DWORD size, DWORD timeout) {
    OVERLAPPED op = { .hEvent = CreateEventW(NULL, TRUE, FALSE, NULL) };
    if (!op.hEvent) return 0;
    DWORD count = 0;
    BOOL ready = send ? WriteFile(pipe, data, size, &count, &op) : ReadFile(pipe, data, size, &count, &op);
    if (!ready && GetLastError() == ERROR_IO_PENDING) {
        DWORD wait = !send && timeout == INFINITE ? 5000 : timeout;
        while (WaitForSingleObject(op.hEvent, wait) != WAIT_OBJECT_0) {
            if (timeout != INFINITE) {
                CancelIoEx(pipe, &op);
                break;
            }
            // Probe a redirected byte stream without injecting protocol bytes.
            HANDLE output = GetStdHandle(STD_OUTPUT_HANDLE);
            DWORD ignored;
            if (GetFileType(output) == FILE_TYPE_PIPE && !WriteFile(output, "", 0, &ignored, NULL)) ExitProcess(0);
        }
        if (!GetOverlappedResult(pipe, &op, &count, TRUE)) count = 0;
    }
    CloseHandle(op.hEvent);
    return count;
}

static HANDLE connectHost(void) {
    wchar_t mutex[128];
    swprintf(mutex, 128, L"Local\\%ls.Start", pipeName + 9);
    HANDLE election = CreateMutexW(NULL, FALSE, mutex), child = NULL, pipe = INVALID_HANDLE_VALUE;
    if (!election || WaitForSingleObject(election, 10000) > WAIT_ABANDONED) return INVALID_HANDLE_VALUE;
    int attempts = 0;
    ULONGLONG deadline = GetTickCount64() + 10000;
    while (GetTickCount64() < deadline) {
        pipe = CreateFileW(pipeName, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, NULL);
        if (pipe != INVALID_HANDLE_VALUE) {
            char hello[16];
            DWORD n = 0;
            if (!authenticate(pipe)) {
                CloseHandle(pipe);
                pipe = INVALID_HANDLE_VALUE;
                break;
            }
            while (n < sizeof(hello) && transfer(pipe, FALSE, hello+n, 1, 3000) == 1 && hello[n++] != '\n') {}
            if ((n == 12 && !memcmp(hello,"FileKite/1\r\n",12)) || (n == 11 && !memcmp(hello,"FileKite/1\n",11))) break;
            CloseHandle(pipe);
            pipe = INVALID_HANDLE_VALUE;
            if (n) break;
        } else if (GetLastError() == ERROR_FILE_NOT_FOUND) {
            if (!child && (++attempts > 2 || !(child = startHost()))) break;
            if (WaitForSingleObject(child, 10) == WAIT_OBJECT_0) {
                CloseHandle(child);
                child = NULL;
            }
        } else if (GetLastError() == ERROR_PIPE_BUSY) WaitNamedPipeW(pipeName, 100);
        else break;
        Sleep(10);
    }
    if (child) CloseHandle(child);
    ReleaseMutex(election);
    CloseHandle(election);
    return pipe;
}

static DWORD WINAPI downstream(void *pipe) {
    HANDLE output = GetStdHandle(STD_OUTPUT_HANDLE);
    char buffer[8192];
    DWORD count, written;
    while ((count = transfer(pipe, FALSE, buffer, sizeof(buffer), INFINITE))) {
        for (DWORD i = 0; i < count; i += written)
            if (!WriteFile(output, buffer+i, count-i, &written, NULL) || !written) ExitProcess(0);
    }
    ExitProcess(0);
}

int wmain(int argc, wchar_t **argv) {
    if (!endpoint(argc, argv)) {
        fputs("Usage: FileKite.McpServer.exe [--profile <directory>]\n", stderr);
        return 1;
    }
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE), pipe = INVALID_HANDLE_VALUE;
    char buffer[8192];
    DWORD count, sent;
    while (ReadFile(input, buffer, sizeof(buffer), &count, NULL) && count) {
        if (pipe == INVALID_HANDLE_VALUE) {
            pipe = connectHost();
            HANDLE worker = pipe == INVALID_HANDLE_VALUE ? NULL : CreateThread(NULL, 0, downstream, pipe, 0, NULL);
            if (!worker) {
                fputs("Could not connect to the FileKite workbench.\n", stderr);
                return 1;
            }
            CloseHandle(worker);
        }
        for (DWORD i = 0; i < count; i += sent)
            if (!(sent = transfer(pipe, TRUE, buffer+i, count-i, INFINITE))) return 1;
    }
    return 0;
}
