// The five command groups mirror the approved workbench. Display text is also the user instruction.
export const commands = {
    space: [
        [
            "search",
            ["判断这是什么、能不能删", "判斷這是什麼、能不能刪", "What is this, and can I delete it?"],
            [
                "结合本地取证分析软件归属、进程占用与风险等级",
                "結合本機取證分析軟體歸屬、程序佔用與風險等級",
                "Use local evidence to explain ownership, locks and risk level.",
            ],
            "",
        ],
        [
            "compass",
            [
                "查看这个文件夹，判断里面哪些能删除",
                "查看這個資料夾，判斷裡面哪些能刪除",
                "Inspect this folder for items I can delete",
            ],
            [
                "针对大目录逐层拆解，指出具体可删子目录与必须保留项",
                "針對大目錄逐層分析，指出可刪除的子目錄與應保留項目",
                "Identify specific subfolders to clean and items to keep.",
            ],
            "",
        ],
        [
            "unlock",
            ["反查归属软件与进程占用", "反查所屬軟體與佔用程序", "Find the owning app and locking processes"],
            [
                "检查是否为已卸载残留以及当前被哪个进程锁定",
                "檢查是否為已解除安裝軟體的殘留，以及目前的佔用程序",
                "Check for uninstalled software remnants and live file locks.",
            ],
            "",
        ],
        [
            "organize",
            [
                "给出整理归档方案并推送预览",
                "提出整理歸檔方案並推送預覽",
                "Propose an organizing plan and preview it",
            ],
            [
                "让 AI 按类型与修改时间生成整理计划（联动批处理）",
                "請 AI 按類型與修改時間建立整理計畫",
                "Group by type and modification time before copying.",
            ],
            "organize",
        ],
    ],
    search: [
        [
            "search",
            [
                "判断所选文件用途与能否删除",
                "判斷所選檔案用途與能否刪除",
                "Explain the selected files and deletion risks",
            ],
            [
                "采集路径、大小、时间与软件归属给出结论",
                "依據路徑、大小、時間與軟體歸屬提供結論",
                "Use path, size, timestamps and installed software evidence.",
            ],
            "",
        ],
        [
            "edit",
            ["帮我生成批量改名计划", "幫我產生批次重新命名計畫", "Build a batch rename plan"],
            [
                "让 AI 按统一规则生成「原名 → 目标名」预览",
                "依統一規則產生「原名 → 目標名」預覽",
                "Preview consistent source → target names.",
            ],
            "rename",
        ],
        [
            "convert",
            ["帮我生成离线格式转换计划", "幫我產生離線格式轉換計畫", "Plan an offline format conversion"],
            [
                "自动匹配 Magick.NET / FFmpeg / LibreOffice 生成转换预览",
                "比對可用的本機轉換引擎，產生轉換預覽",
                "Match files to available local conversion engines.",
            ],
            "convert",
        ],
    ],
    staging: [
        [
            "edit",
            [
                "按统一规范生成批量改名预览",
                "按統一規範產生批次重新命名預覽",
                "Preview consistent names for these items",
            ],
            [
                "例如「日期_主题_序号」，生成后在「批处理」核对执行",
                "例如「日期_主題_序號」，在「批次處理」核對執行",
                "Review a date, topic and sequence rule in Batch.",
            ],
            "rename",
        ],
        [
            "convert",
            [
                "转为更省空间的格式（如 PNG → WebP）",
                "轉為更省空間的格式（如 PNG → WebP）",
                "Convert to a smaller format such as WebP",
            ],
            [
                "调用纸鸢本地离线引擎，生成转换前后体积预估计划",
                "以紙鳶本機離線引擎預覽轉換方案",
                "Preview conversions with FileKite’s offline engines.",
            ],
            "convert",
        ],
        [
            "organize",
            [
                "按类型与日期分类整理到目标目录",
                "按類型與日期分類整理到目標目錄",
                "Organize by type and date into a target folder",
            ],
            [
                "生成保留原件的整理目录树计划，确认后再复制",
                "產生保留原件的整理計畫，確認後複製",
                "Preview the destination tree, then confirm copying.",
            ],
            "organize",
        ],
        [
            "search",
            [
                "批量评估暂存项中哪些可以安全删除",
                "批次評估暫存項目中哪些可以安全刪除",
                "Assess which staged items can be deleted",
            ],
            ["逐项输出用途与风险等级", "逐項輸出用途與風險等級", "Give the purpose and risk for each item."],
            "",
        ],
    ],
    batch: [
        [
            "cleanup",
            ["让 AI 调整当前预览规则", "讓 AI 調整目前預覽規則", "Refine the current preview rules"],
            [
                "例如修改编号位数、输出格式或跳过特定扩展名",
                "例如修改編號位數、輸出格式或略過指定副檔名",
                "Change numbering, output formats or extensions to skip.",
            ],
            "",
        ],
        [
            "shield",
            [
                "让 AI 复核冲突、覆盖与可逆性风险",
                "讓 AI 複核衝突、覆寫與可逆性風險",
                "Review conflicts, overwrites and reversibility",
            ],
            [
                "执行前核查是否有重名、非法字符或高风险路径",
                "執行前檢查重名、不合法字元或高風險路徑",
                "Check for collisions, invalid names and high-risk paths.",
            ],
            "",
        ],
    ],
    cleanup: [
        [
            "target",
            [
                "让 AI 推荐每组最应保留哪份原件",
                "讓 AI 建議每組最應保留哪份原件",
                "Recommend which original to keep in each group",
            ],
            [
                "按路径语义（项目目录优先于下载/桌面）与时间给出建议",
                "依路徑用途與時間提供建議",
                "Consider project locations, other paths and timestamps.",
            ],
            "",
        ],
        [
            "unlock",
            [
                "判断占用进程能不能安全关闭",
                "判斷佔用程序能不能安全關閉",
                "Assess whether locking processes can close safely",
            ],
            [
                "识别系统关键进程 vs 普通后台进程，避免误杀丢失数据",
                "辨識關鍵系統程序和一般背景程序，避免資料遺失",
                "Distinguish critical services from ordinary applications.",
            ],
            "",
        ],
        [
            "cleanup",
            [
                "复核残留目录是否仍被其他软件共享",
                "複核殘留目錄是否仍由其他軟體共用",
                "Check whether other apps share these remnants",
            ],
            [
                "结合 BCU 清单判断是否可放心回收",
                "結合 BCU 清單評估能否安全回收",
                "Review installed software evidence before recycling.",
            ],
            "",
        ],
    ],
};

export function releaseInactiveStorage(state) {
    if (state.module === "space" && (state.tab === "growth" || state.tab === "migrate")) return;
    if (!state.storage?.previewId) state.storage = null;
}
