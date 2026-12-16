using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Core.Features.Search;

public static class SearchPinyin
{
    // ICU is supplied by Windows. Transliterate a Han run together so ICU can use its contextual readings.
    private static readonly object Sync = new();
    private readonly record struct Forms(string Full, string Keyboard, string Initials);
    private static readonly Dictionary<string, Forms> HanRuns = new(StringComparer.Ordinal);
    private static readonly Lazy<Transliterator?> HanLatin = new(Open);
    private static readonly Lazy<uint> IcuVersion = new(ReadIcuVersion);

    /// <summary>Identifies the ICU data used for derived search keys. Zero requires live matching.</summary>
    public static uint SearchKeyVersion => IcuVersion.Value;

    public static void ClearCache()
    {
        lock (Sync)
        {
            HanRuns.Clear();
            HanRuns.TrimExcess();
        }
    }

    /// <summary>Builds the full, keyboard and initial strings used by ASCII filename searches.
    /// Other literal scripts or an unavailable reading retain the regular per-name matcher.</summary>
    public static bool TryGetSearchKeys(string name, out (string Full, string Keyboard, string Initials) keys)
        => TryGetSearchKeys(name.AsSpan(), out keys);

    public static bool TryGetSearchKeys(ReadOnlySpan<char> name, out (string Full, string Keyboard, string Initials) keys)
    {
        keys = ("", "", "");
        StringBuilder? full = null, keyboard = null, initials = null;
        int unchanged = 0;
        for (int i = 0; i < name.Length;)
        {
            if (Rune.DecodeFromUtf16(name[i..], out var rune, out var consumed) != System.Buffers.OperationStatus.Done) return false;
            if (!IsHan(rune))
            {
                // Punctuation and emoji remain literal separators. A cased letter
                // from another script can have a non-obvious OrdinalIgnoreCase fold.
                if (!rune.IsAscii && Rune.IsLetterOrDigit(rune)) return false;
                i += consumed;
                continue;
            }
            int start = i;
            do { i += consumed; }
            while (i < name.Length && Rune.DecodeFromUtf16(name[i..], out rune, out consumed) == System.Buffers.OperationStatus.Done && IsHan(rune));
            if (Romanize(name[start..i]) is not { } forms) return false;
            full ??= new StringBuilder(name.Length * 2);
            keyboard ??= new StringBuilder(name.Length * 2);
            initials ??= new StringBuilder(name.Length);
            full.Append(name[unchanged..start]).Append(forms.Full);
            keyboard.Append(name[unchanged..start]).Append(forms.Keyboard);
            initials.Append(name[unchanged..start]).Append(forms.Initials);
            unchanged = i;
        }
        if (full != null)
            keys = (full.Append(name[unchanged..]).ToString(),
                keyboard!.Append(name[unchanged..]).ToString(),
                initials!.Append(name[unchanged..]).ToString());
        return true;
    }

    private static uint ReadIcuVersion()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            var bytes = new byte[4];
            GetVersion(bytes);
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    public static bool IsQuery(string text)
    {
        bool letter = false;
        foreach (var c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('ü' or 'Ü')) return false;
            letter |= !char.IsAsciiDigit(c);
        }
        return letter;
    }

    public static bool Matches(string name, string query) => Matches(name.AsSpan(), query);

    public static bool Matches(ReadOnlySpan<char> name, string query)
    {
        if (!IsQuery(query)) return false;
        bool keyboard = query.AsSpan().IndexOfAny("vVüÜ") >= 0;
        if (keyboard) query = query.Replace("ü", "v", StringComparison.OrdinalIgnoreCase);
        // Mixed names (e.g. 第2版) need full spelling across Han/ASCII boundaries.
        // Most fit in these buffers; only unusually long names grow them.
        Span<char> full = stackalloc char[192], initials = stackalloc char[96];
        int unchanged = 0, fullLength = 0, initialLength = 0;
        for (var i = 0; i < name.Length;)
        {
            if (name[i] < '\u3400' || Rune.DecodeFromUtf16(name[i..], out var rune, out _) != System.Buffers.OperationStatus.Done || !IsHan(rune)) { i++; continue; }
            int start = i;
            do { i += rune.Utf16SequenceLength; }
            while (i < name.Length && Rune.DecodeFromUtf16(name[i..], out rune, out _) == System.Buffers.OperationStatus.Done && IsHan(rune));
            var forms = Romanize(name[start..i]);
            if (forms == null) return false;
            // Most numbered filenames share a Han run. It can match without reconstructing either full filename.
            var spelling = keyboard ? forms.Value.Keyboard : forms.Value.Full;
            if (spelling.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                forms.Value.Initials.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            if (fullLength == 0 && (start == 0 || !char.IsAsciiLetterOrDigit(name[start - 1])) &&
                (i == name.Length || !char.IsAsciiLetterOrDigit(name[i])))
            {
                unchanged = i;
                continue;
            }
            Append(ref full, ref fullLength, name[unchanged..start], spelling);
            Append(ref initials, ref initialLength, name[unchanged..start], forms.Value.Initials);
            unchanged = i;
        }
        if (fullLength == 0) return unchanged > 0 && name.Contains(query, StringComparison.OrdinalIgnoreCase);
        Append(ref full, ref fullLength, name[unchanged..], "");
        Append(ref initials, ref initialLength, name[unchanged..], "");
        return full[..fullLength].Contains(query, StringComparison.OrdinalIgnoreCase) ||
            initials[..initialLength].Contains(query, StringComparison.OrdinalIgnoreCase);

        static void Append(ref Span<char> buffer, ref int used, scoped ReadOnlySpan<char> literal, string spelling)
        {
            int required = checked(used + literal.Length + spelling.Length);
            if (buffer.Length < required)
            {
                var larger = new char[Math.Max(required, buffer.Length * 2)];
                buffer[..used].CopyTo(larger);
                buffer = larger;
            }
            literal.CopyTo(buffer[used..]);
            spelling.CopyTo(buffer[(used + literal.Length)..]);
            used = required;
        }
    }

    private static Forms? Romanize(ReadOnlySpan<char> run)
    {
        lock (Sync)
        {
            var cache = HanRuns.GetAlternateLookup<ReadOnlySpan<char>>();
            if (cache.TryGetValue(run, out var result)) return result;
            if (HanLatin.Value is not { } converter) return null;
            int capacity = run.Length * 12 + 16;
            char[]? rented = capacity > 512 ? System.Buffers.ArrayPool<char>.Shared.Rent(capacity) : null;
            Span<char> buffer = rented is not null ? rented.AsSpan(0, capacity) : stackalloc char[capacity];
            try
            {
                run.CopyTo(buffer);
                int length = run.Length, limit = length, error = 0;
                TransformRef(converter, ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(buffer)), ref length, buffer.Length, 0, ref limit, ref error);
                if (error > 0) return null;
                Span<char> fullBuf = length <= 256 ? stackalloc char[length] : new char[length];
                Span<char> keyBuf = length <= 256 ? stackalloc char[length] : new char[length];
                Span<char> initBuf = run.Length <= 128 ? stackalloc char[run.Length * 2 + 4] : new char[run.Length * 2 + 4];
                int fullLen = 0, initLen = 0;
                bool hasV = false, first = true;
                foreach (char c in buffer[..length])
                {
                    if (char.IsWhiteSpace(c)) { first = true; continue; }
                    if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
                    {
                        if (c == '\u0308' && fullLen > 0 && fullBuf[fullLen - 1] == 'u')
                        {
                            if (!hasV)
                            {
                                fullBuf[..fullLen].CopyTo(keyBuf);
                                hasV = true;
                            }
                            keyBuf[fullLen - 1] = 'v';
                        }
                        continue;
                    }
                    fullBuf[fullLen] = c;
                    if (hasV) keyBuf[fullLen] = c;
                    fullLen++;
                    if (first && initLen < initBuf.Length) initBuf[initLen++] = c;
                    first = false;
                }
                var spelling = new string(fullBuf[..fullLen]);
                result = new(spelling, hasV ? new string(keyBuf[..fullLen]) : spelling, new string(initBuf[..initLen]));
                if (HanRuns.Count >= 16384) HanRuns.Clear();
                cache.TryAdd(run, result);
                return result;
            }
            finally
            {
                if (rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private static bool IsHan(Rune rune) => rune.Value is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af;

    private static Transliterator? Open()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            int error = 0;
            var converter = OpenNative("Han-Latin; NFD", -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref error);
            if (error <= 0 && !converter.IsInvalid) return converter;
            converter.Dispose();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    private sealed class Transliterator : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Transliterator() : base(true) { }
        protected override bool ReleaseHandle() { SearchPinyin.Close(handle); return true; }
    }

    [DllImport("icu.dll", EntryPoint = "utrans_openU", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern Transliterator OpenNative(string id, int idLength, int direction, IntPtr rules, int rulesLength, IntPtr parseError, ref int error);
    [DllImport("icu.dll", EntryPoint = "utrans_transUChars", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void TransformRef(Transliterator converter, ref ushort buffer, ref int length, int capacity, int start, ref int limit, ref int error);
    [DllImport("icu.dll", EntryPoint = "utrans_close", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void Close(IntPtr converter);

    [DllImport("icu.dll", EntryPoint = "u_getVersion", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void GetVersion([Out] byte[] version);
}
