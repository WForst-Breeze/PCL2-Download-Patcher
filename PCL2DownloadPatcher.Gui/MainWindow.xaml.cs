using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PCL2DownloadPatcher.Gui;

public partial class MainWindow : Window
{
    private readonly string? _initialPath;
    private InspectResult? _lastInspect;
    private bool _isBusy;

    public MainWindow(string? initialPath = null)
    {
        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            _initialPath = initialPath;
            TxtTargetPath.Text = initialPath;
        }
        else
        {
            string localExe = Path.Combine(Environment.CurrentDirectory, "Plain Craft Launcher 2.exe");
            if (File.Exists(localExe))
            {
                _initialPath = localExe;
                TxtTargetPath.Text = localExe;
            }
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AppendLog("PCL2 游戏下载功能恢复补丁 GUI 已就绪。");
        if (!string.IsNullOrWhiteSpace(_initialPath))
        {
            await InspectPathAsync(_initialPath);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] items && items.Length > 0)
        {
            TxtTargetPath.Text = items[0];
            await InspectPathAsync(items[0]);
        }
    }

    private async void TxtTargetPath_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_isBusy)
        {
            await InspectPathAsync(TxtTargetPath.Text);
        }
    }

    private async void BtnBrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 Plain Craft Launcher 2.exe",
            Filter = "PCL2 可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };

        string currentDir = TryGetExistingDirectory(TxtTargetPath.Text);
        if (!string.IsNullOrEmpty(currentDir))
        {
            dlg.InitialDirectory = currentDir;
        }

        if (dlg.ShowDialog(this) == true)
        {
            TxtTargetPath.Text = dlg.FileName;
            await InspectPathAsync(dlg.FileName);
        }
    }

    private async void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择包含 Plain Craft Launcher 2.exe 的目录"
        };

        string currentDir = TryGetExistingDirectory(TxtTargetPath.Text);
        if (!string.IsNullOrEmpty(currentDir))
        {
            dlg.InitialDirectory = currentDir;
        }

        if (dlg.ShowDialog(this) == true)
        {
            TxtTargetPath.Text = dlg.FolderName;
            await InspectPathAsync(dlg.FolderName);
        }
    }

    private async void BtnRecheck_Click(object sender, RoutedEventArgs e)
    {
        await InspectPathAsync(TxtTargetPath.Text);
    }

    private void ChkDisableUpdate_Changed(object sender, RoutedEventArgs e)
    {
        UpdateActionButtonState();
    }

    private async void BtnApplyPatch_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _lastInspect is null)
        {
            return;
        }

        string exePath = _lastInspect.ExePath;
        bool createBackup = ChkCreateBackup.IsChecked == true;
        bool disableUpdate = ChkDisableUpdate.IsChecked == true;

        SetBusy(true);
        try
        {
            AppendLog($"开始应用补丁：{exePath} (备份={createBackup}, 禁用更新={disableUpdate})");
            PatchResult result = await Task.Run(() =>
                PePatcher.ApplyPatch(exePath, new PatchOptions(createBackup, disableUpdate)));

            ApplyInspectToUi(result.InspectAfter);
            if (result.Success)
            {
                AppendLog($"[成功] {result.Message}");
                AppendLog($"  修补前 SHA-256: {result.BeforeSha256}");
                AppendLog($"  修补后 SHA-256: {result.AfterSha256}");
                if (!string.IsNullOrEmpty(result.BackupPath))
                {
                    AppendLog($"  原始备份路径: {result.BackupPath}");
                }
            }
            else
            {
                AppendLog($"[失败] {result.Message}");
                MessageBox.Show(this, result.Message, "补丁应用失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] {ex.Message}");
            MessageBox.Show(this, ex.Message, "补丁应用出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _lastInspect is null)
        {
            return;
        }

        string exePath = _lastInspect.ExePath;
        MessageBoxResult confirm = MessageBox.Show(
            this,
            $"确认从备份文件还原以下程序吗？\n{exePath}.bak\n  -> {exePath}",
            "确认还原",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        SetBusy(true);
        try
        {
            AppendLog($"正在从备份还原：{exePath}.bak");
            PatchResult result = await Task.Run(() => PePatcher.RestoreBackup(exePath));
            ApplyInspectToUi(result.InspectAfter);

            if (result.Success)
            {
                AppendLog($"[成功] {result.Message}");
                AppendLog($"  还原前 SHA-256: {result.BeforeSha256}");
                AppendLog($"  还原后 SHA-256: {result.AfterSha256}");
            }
            else
            {
                AppendLog($"[失败] {result.Message}");
                MessageBox.Show(this, result.Message, "还原失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] {ex.Message}");
            MessageBox.Show(this, ex.Message, "还原出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_lastInspect is null || !File.Exists(_lastInspect.ExePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_lastInspect.ExePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] 无法打开目录：{ex.Message}");
        }
    }

    private void BtnLaunchPcl_Click(object sender, RoutedEventArgs e)
    {
        if (_lastInspect is null || !File.Exists(_lastInspect.ExePath))
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(_lastInspect.ExePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = _lastInspect.ExePath,
                WorkingDirectory = string.IsNullOrEmpty(dir) ? Environment.CurrentDirectory : dir,
                UseShellExecute = true
            });
            AppendLog($"已启动 PCL2：{_lastInspect.ExePath}");
        }
        catch (Exception ex)
        {
            AppendLog($"[错误] 启动 PCL2 失败：{ex.Message}");
            MessageBox.Show(this, $"启动失败：{ex.Message}", "启动 PCL2", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        TxtLog.Clear();
    }

    private async Task InspectPathAsync(string? rawPath)
    {
        if (_isBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            AppendLog("请先选择或输入 PCL2 程序路径或所在目录。");
            return;
        }

        SetBusy(true);
        try
        {
            InspectResult result = await Task.Run(() =>
            {
                string resolved = PePatcher.ResolveTargetExePath(rawPath);
                return PePatcher.Inspect(resolved);
            });

            TxtTargetPath.Text = result.ExePath;
            ApplyInspectToUi(result);
            AppendLog($"检测完成：{result.ExePath} | 版本={result.FileVersion} | 状态={result.Status}");
        }
        catch (Exception ex)
        {
            _lastInspect = null;
            ClearInspectUi(ex.Message);
            AppendLog($"[检测失败] {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyInspectToUi(InspectResult info)
    {
        _lastInspect = info;

        TxtFileVersion.Text = info.FileVersion;
        TxtFileSize.Text = $"{info.FileSize:N0} 字节";
        TxtBackupState.Text = info.BackupExists ? "已存在 (.bak)" : "无备份";
        TxtSha256.Text = info.Sha256;
        TxtDiagnostic.Text = info.DiagnosticMessage;

        if (info.UpdateStartMethod is { } upd)
        {
            TxtUpdateState.Text = upd.IsPatched
                ? $"已禁用 (0x{upd.FileOffset:X})"
                : $"保留原版 (0x{upd.FileOffset:X})";
        }
        else
        {
            TxtUpdateState.Text = "未检测到 UpdateStart";
        }

        if (info.HasDeveloperKeyMethod is { } gate)
        {
            TxtDownloadGate.Text = $"get_HasDeveloperKey | RVA=0x{gate.Rva:X} | Offset=0x{gate.FileOffset:X} | IL={gate.CurrentIlHex}";
        }
        else
        {
            TxtDownloadGate.Text = "未找到 get_HasDeveloperKey";
        }

        TxtCallersHeader.Text = $"关联调用点（{info.Callers.Count} 处）";
        ListCallers.ItemsSource = info.Callers.Select(FormatCallerDisplay).ToList();

        UpdateStatusBadge(info.Status);
        UpdateActionButtonState();
    }

    private void ClearInspectUi(string errorMessage)
    {
        TxtFileVersion.Text = "-";
        TxtFileSize.Text = "-";
        TxtBackupState.Text = "-";
        TxtUpdateState.Text = "-";
        TxtDownloadGate.Text = "-";
        TxtSha256.Text = "-";
        TxtDiagnostic.Text = errorMessage;
        TxtCallersHeader.Text = "关联调用点（0 处）";
        ListCallers.ItemsSource = null;
        UpdateStatusBadge(null);
        UpdateActionButtonState();
    }

    private void UpdateStatusBadge(PatchStatus? status)
    {
        switch (status)
        {
            case PatchStatus.Patched:
                BadgeStatus.Background = CreateBrush("#DCFCE7");
                BadgeStatus.BorderBrush = CreateBrush("#86EFAC");
                TxtStatusBadge.Foreground = CreateBrush("#15803D");
                TxtStatusBadge.Text = "已解锁下载";
                break;
            case PatchStatus.Unpatched:
                BadgeStatus.Background = CreateBrush("#FEF3C7");
                BadgeStatus.BorderBrush = CreateBrush("#FCD34D");
                TxtStatusBadge.Foreground = CreateBrush("#B45309");
                TxtStatusBadge.Text = "未修补（下载受限）";
                break;
            case PatchStatus.LegacyRestrictConst:
            case PatchStatus.Unsupported:
                BadgeStatus.Background = CreateBrush("#FEE2E2");
                BadgeStatus.BorderBrush = CreateBrush("#FCA5A5");
                TxtStatusBadge.Foreground = CreateBrush("#B91C1C");
                TxtStatusBadge.Text = status == PatchStatus.LegacyRestrictConst ? "旧版裁剪版本" : "不支持的目标";
                break;
            default:
                BadgeStatus.Background = CreateBrush("#E2E8F0");
                BadgeStatus.BorderBrush = CreateBrush("#CBD5E1");
                TxtStatusBadge.Foreground = CreateBrush("#475569");
                TxtStatusBadge.Text = "未检测";
                break;
        }
    }

    private void UpdateActionButtonState()
    {
        if (_isBusy || _lastInspect is null)
        {
            BtnApplyPatch.IsEnabled = false;
            BtnApplyPatch.Content = "应用补丁（恢复下载）";
            BtnRestore.IsEnabled = false;
            BtnOpenFolder.IsEnabled = false;
            BtnLaunchPcl.IsEnabled = false;
            return;
        }

        bool fileExists = File.Exists(_lastInspect.ExePath);
        BtnOpenFolder.IsEnabled = fileExists;
        BtnLaunchPcl.IsEnabled = fileExists;
        BtnRestore.IsEnabled = _lastInspect.BackupExists;

        bool wantDisableUpdate = ChkDisableUpdate.IsChecked == true;
        bool updateCanBeDisabled = wantDisableUpdate
            && _lastInspect.UpdateStartMethod is not null
            && !_lastInspect.UpdateStartMethod.IsPatched;

        if (_lastInspect.Status == PatchStatus.Unpatched)
        {
            BtnApplyPatch.Content = "应用补丁（恢复下载）";
            BtnApplyPatch.IsEnabled = true;
        }
        else if (_lastInspect.Status == PatchStatus.Patched && updateCanBeDisabled)
        {
            BtnApplyPatch.Content = "应用禁用更新补丁";
            BtnApplyPatch.IsEnabled = true;
        }
        else if (_lastInspect.Status == PatchStatus.Patched)
        {
            BtnApplyPatch.Content = "已处于目标状态";
            BtnApplyPatch.IsEnabled = false;
        }
        else
        {
            BtnApplyPatch.Content = "应用补丁（恢复下载）";
            BtnApplyPatch.IsEnabled = false;
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        BtnBrowseFile.IsEnabled = !busy;
        BtnBrowseFolder.IsEnabled = !busy;
        BtnRecheck.IsEnabled = !busy;
        ChkCreateBackup.IsEnabled = !busy;
        ChkDisableUpdate.IsEnabled = !busy;
        UpdateActionButtonState();
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        TxtLog.AppendText(line);
        TxtLog.ScrollToEnd();
    }

    private static string FormatCallerDisplay(string caller)
    {
        string description = caller switch
        {
            var s when s.Contains("PageDownloadInstall::LoaderInit", StringComparison.Ordinal) => "Minecraft 原版与加载器下载页",
            var s when s.Contains("ModModpack::ModpackInstall", StringComparison.Ordinal) => "整合包导入与安装",
            var s when s.Contains("PageDownloadModify::LoadInstanceFinished", StringComparison.Ordinal) => "修改已安装实例 MC 版本",
            var s when s.Contains("PageDownloadResourceDetail::InitializeStackResourceVersions", StringComparison.Ordinal) => "社区资源页整合包一键安装",
            var s when s.Contains("_Closure$__25-0::_Lambda$__0", StringComparison.Ordinal) => "拖拽整合包到窗口安装",
            _ => "下载控制调用点"
        };
        return $"{caller}  —  {description}";
    }

    private static string TryGetExistingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string clean = path.Trim().Trim('"');
        if (Directory.Exists(clean))
        {
            return clean;
        }

        string? parent = Path.GetDirectoryName(clean);
        return !string.IsNullOrEmpty(parent) && Directory.Exists(parent) ? parent : string.Empty;
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
