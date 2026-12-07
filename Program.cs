using System.Text;

namespace PCL2DownloadPatcher;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        bool checkOnly = false;
        bool restore = false;
        bool disableUpdate = false;
        bool noBackup = false;
        bool showHelp = false;
        string? inputPath = null;

        foreach (string arg in args)
        {
            switch (arg.ToLowerInvariant())
            {
                case "--help":
                case "-h":
                case "/?":
                    showHelp = true;
                    break;
                case "--check":
                case "-c":
                    checkOnly = true;
                    break;
                case "--restore":
                case "-r":
                    restore = true;
                    break;
                case "--disable-update":
                    disableUpdate = true;
                    break;
                case "--no-backup":
                    noBackup = true;
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"错误：未知参数 {arg}");
                        PrintUsage();
                        return 2;
                    }
                    inputPath = arg;
                    break;
            }
        }

        if (showHelp)
        {
            PrintUsage();
            return 0;
        }

        if (checkOnly && restore)
        {
            Console.Error.WriteLine("错误：--check 与 --restore 不能同时使用。");
            return 2;
        }

        if (string.IsNullOrWhiteSpace(inputPath))
        {
            string localDefault = Path.Combine(Environment.CurrentDirectory, "Plain Craft Launcher 2.exe");
            if (File.Exists(localDefault))
            {
                inputPath = localDefault;
            }
            else if (!Console.IsInputRedirected)
            {
                Console.Write("请输入 PCL2 可执行文件或所在目录路径（可直接拖入窗口）：");
                inputPath = Console.ReadLine();
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath))
        {
            PrintUsage();
            return 2;
        }

        try
        {
            string exePath = PePatcher.ResolveTargetExePath(inputPath);

            if (checkOnly)
            {
                InspectResult info = PePatcher.Inspect(exePath);
                PrintInspectReport(info);
                return info.Status is PatchStatus.Patched or PatchStatus.Unpatched ? 0 : 1;
            }

            if (restore)
            {
                PatchResult restoreResult = PePatcher.RestoreBackup(exePath);
                PrintPatchResult(restoreResult);
                return restoreResult.Success ? 0 : 1;
            }

            PatchResult result = PePatcher.ApplyPatch(
                exePath,
                new PatchOptions(
                    CreateBackup: !noBackup,
                    DisableAutoUpdate: disableUpdate
                ));
            PrintPatchResult(result);
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"执行失败：{ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            PCL2 游戏下载功能恢复补丁工具 (适用 2.99.1.0+)

            用法:
              PCL2DownloadPatcher.exe [选项] <PCL2目录或EXE路径>

            选项:
              -c, --check           仅检测目标 PCL2 状态与受限调用点，不修改文件
              -r, --restore         从同目录的 .bak 备份还原原始 PCL2
              --disable-update      同时禁用自动更新 (ModSecret.UpdateStart -> ret)，防止更新覆盖补丁
              --no-backup           修补前不生成 .bak 备份
              -h, --help            显示此帮助信息

            示例:
              PCL2DownloadPatcher.exe "E:\Minecraft\Default"
              PCL2DownloadPatcher.exe --check "E:\Minecraft\Default"
              PCL2DownloadPatcher.exe --disable-update "E:\Minecraft\Default\Plain Craft Launcher 2.exe"
              PCL2DownloadPatcher.exe --restore "E:\Minecraft\Default"
            """);
    }

    private static void PrintInspectReport(InspectResult info)
    {
        Console.WriteLine("========== PCL2 状态检测报告 ==========");
        Console.WriteLine($"目标文件 : {info.ExePath}");
        Console.WriteLine($"文件版本 : {info.FileVersion}");
        Console.WriteLine($"文件大小 : {info.FileSize:N0} 字节");
        Console.WriteLine($"SHA-256  : {info.Sha256}");
        Console.WriteLine($"当前状态 : {FormatStatus(info.Status)}");
        Console.WriteLine($"诊断说明 : {info.DiagnosticMessage}");
        Console.WriteLine($"备份存在 : {(info.BackupExists ? info.ExePath + ".bak" : "否")}");

        if (info.HasDeveloperKeyMethod is { } gate)
        {
            Console.WriteLine($"下载开关 : PCL.ModSecret::{gate.MethodName} (Token=0x{gate.Token:X8}, RVA=0x{gate.Rva:X}, FileOffset=0x{gate.FileOffset:X}, Capacity={gate.TotalBodyCapacity}B, Patched={gate.IsPatched})");
            Console.WriteLine($"当前 IL  : {gate.CurrentIlHex}");
        }

        if (info.UpdateStartMethod is { } upd)
        {
            Console.WriteLine($"更新入口 : PCL.ModSecret::{upd.MethodName} (Token=0x{upd.Token:X8}, RVA=0x{upd.Rva:X}, FileOffset=0x{upd.FileOffset:X}, Disabled={upd.IsPatched})");
        }

        if (info.Callers.Count > 0)
        {
            Console.WriteLine($"关联调用点 ({info.Callers.Count} 处):");
            foreach (string caller in info.Callers)
            {
                Console.WriteLine($"  - {caller}");
            }
        }
    }

    private static void PrintPatchResult(PatchResult result)
    {
        Console.WriteLine("========== PCL2 补丁执行结果 ==========");
        Console.WriteLine($"执行状态 : {(result.Success ? "成功" : "失败")}");
        Console.WriteLine($"结果说明 : {result.Message}");
        Console.WriteLine($"目标文件 : {result.InspectAfter.ExePath}");
        Console.WriteLine($"文件版本 : {result.InspectAfter.FileVersion}");
        Console.WriteLine($"修补前 SHA-256 : {result.BeforeSha256}");
        Console.WriteLine($"修补后 SHA-256 : {result.AfterSha256}");

        if (!string.IsNullOrEmpty(result.BackupPath))
        {
            Console.WriteLine($"备份路径 : {result.BackupPath}");
        }

        if (result.InspectAfter.HasDeveloperKeyMethod is { } gate)
        {
            Console.WriteLine($"下载开关 IL : {gate.CurrentIlHex} (RVA=0x{gate.Rva:X}, Offset=0x{gate.FileOffset:X})");
        }

        if (result.InspectAfter.UpdateStartMethod is { } upd)
        {
            Console.WriteLine($"自动更新状态 : {(upd.IsPatched ? "已禁用 (UpdateStart -> ret)" : "保留原版更新")}");
        }

        if (result.InspectAfter.Callers.Count > 0)
        {
            Console.WriteLine($"已解锁调用点 ({result.InspectAfter.Callers.Count} 处):");
            foreach (string caller in result.InspectAfter.Callers)
            {
                Console.WriteLine($"  - {caller}");
            }
        }
    }

    private static string FormatStatus(PatchStatus status) => status switch
    {
        PatchStatus.Unpatched => "未修补（游戏下载受限）",
        PatchStatus.Patched => "已修补（游戏下载已恢复）",
        PatchStatus.LegacyRestrictConst => "旧版编译期裁剪版本（2.99.0.0 / 2.99.0.1）",
        PatchStatus.Unsupported => "不支持的目标",
        _ => status.ToString()
    };
}
