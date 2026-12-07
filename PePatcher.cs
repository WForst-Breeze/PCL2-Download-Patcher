using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace PCL2DownloadPatcher;

public enum PatchStatus
{
    Unpatched,
    Patched,
    LegacyRestrictConst,
    Unsupported
}

public sealed record MethodLocation(
    string MethodName,
    int Token,
    int Rva,
    int FileOffset,
    int TotalBodyCapacity,
    bool IsTiny,
    string CurrentIlHex,
    bool IsPatched
);

public sealed record InspectResult(
    string ExePath,
    string FileVersion,
    long FileSize,
    string Sha256,
    PatchStatus Status,
    string DiagnosticMessage,
    MethodLocation? HasDeveloperKeyMethod,
    MethodLocation? UpdateStartMethod,
    IReadOnlyList<string> Callers,
    bool BackupExists
);

public sealed record PatchOptions(
    bool CreateBackup = true,
    bool DisableAutoUpdate = false
);

public sealed record PatchResult(
    bool Success,
    string Message,
    string BeforeSha256,
    string AfterSha256,
    string? BackupPath,
    bool ModifiedDownloadGate,
    bool ModifiedUpdateStart,
    InspectResult InspectAfter
);

public static class PePatcher
{
    // ECMA-335 Tiny method header: (codeSize << 2) | 0x02
    // codeSize = 2 -> 0x0A, followed by ldc.i4.1 (0x17), ret (0x2A)
    private static readonly byte[] PatchedBoolTrueBody = [0x0A, 0x17, 0x2A];
    private static readonly byte[] ExpectedBoolTrueIl = [0x17, 0x2A];

    // codeSize = 1 -> 0x06, followed by ret (0x2A)
    private static readonly byte[] PatchedVoidRetBody = [0x06, 0x2A];
    private static readonly byte[] ExpectedVoidRetIl = [0x2A];

    // ECMA-335 MethodDef signatures:
    // () -> Boolean: callingConv=0x00, paramCount=0x00, retType=ELEMENT_TYPE_BOOLEAN(0x02)
    private static readonly byte[] SigStaticFuncBool = [0x00, 0x00, 0x02];

    // (Boolean) -> Void: callingConv=0x00, paramCount=0x01, retType=ELEMENT_TYPE_VOID(0x01), param0=ELEMENT_TYPE_BOOLEAN(0x02)
    private static readonly byte[] SigStaticActionBool = [0x00, 0x01, 0x01, 0x02];

    public static string ResolveTargetExePath(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("路径不能为空。", nameof(inputPath));
        }

        string trimmed = inputPath.Trim().Trim('"');
        string fullPath = Path.GetFullPath(trimmed);

        if (File.Exists(fullPath))
        {
            return fullPath;
        }

        if (Directory.Exists(fullPath))
        {
            string defaultExe = Path.Combine(fullPath, "Plain Craft Launcher 2.exe");
            if (File.Exists(defaultExe))
            {
                return defaultExe;
            }

            foreach (string candidate in Directory.EnumerateFiles(fullPath, "*.exe", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    FileVersionInfo info = FileVersionInfo.GetVersionInfo(candidate);
                    if (info.ProductName?.Contains("Plain Craft Launcher", StringComparison.OrdinalIgnoreCase) == true ||
                        info.OriginalFilename?.Contains("Plain Craft Launcher", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // 忽略无法读取版本信息的可执行文件
                }
            }

            throw new FileNotFoundException($"目录中未找到 PCL2 可执行文件：{fullPath}");
        }

        throw new FileNotFoundException($"目标文件或目录不存在：{fullPath}");
    }

    public static InspectResult Inspect(string exePath)
    {
        byte[] bytes = File.ReadAllBytes(exePath);
        string sha256 = ComputeSha256Hex(bytes);
        string version = GetVersionString(exePath);
        bool backupExists = File.Exists(exePath + ".bak");

        return InspectBytes(bytes, exePath, version, sha256, backupExists);
    }

    public static PatchResult ApplyPatch(string exePath, PatchOptions? options = null)
    {
        options ??= new PatchOptions();
        InspectResult initial = Inspect(exePath);

        if (initial.Status is PatchStatus.LegacyRestrictConst or PatchStatus.Unsupported || initial.HasDeveloperKeyMethod is null)
        {
            return new PatchResult(
                Success: false,
                Message: initial.DiagnosticMessage,
                BeforeSha256: initial.Sha256,
                AfterSha256: initial.Sha256,
                BackupPath: null,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: initial
            );
        }

        bool needPatchDownloadGate = !initial.HasDeveloperKeyMethod.IsPatched;
        bool needPatchUpdateStart = options.DisableAutoUpdate
            && initial.UpdateStartMethod is not null
            && !initial.UpdateStartMethod.IsPatched;

        if (!needPatchDownloadGate && !needPatchUpdateStart)
        {
            string alreadyMsg = options.DisableAutoUpdate && initial.UpdateStartMethod is null
                ? "游戏下载功能已处于解锁状态（未找到 UpdateStart 方法，未修改更新逻辑）。"
                : "目标文件已处于期望状态，无需重复修补。";

            return new PatchResult(
                Success: true,
                Message: alreadyMsg,
                BeforeSha256: initial.Sha256,
                AfterSha256: initial.Sha256,
                BackupPath: initial.BackupExists ? exePath + ".bak" : null,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: initial
            );
        }

        if (needPatchDownloadGate && initial.HasDeveloperKeyMethod.TotalBodyCapacity < PatchedBoolTrueBody.Length)
        {
            return new PatchResult(
                Success: false,
                Message: $"get_HasDeveloperKey 方法体空间不足（需要至少 {PatchedBoolTrueBody.Length} 字节，实际 {initial.HasDeveloperKeyMethod.TotalBodyCapacity} 字节）。",
                BeforeSha256: initial.Sha256,
                AfterSha256: initial.Sha256,
                BackupPath: null,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: initial
            );
        }

        if (needPatchUpdateStart && initial.UpdateStartMethod!.TotalBodyCapacity < PatchedVoidRetBody.Length)
        {
            return new PatchResult(
                Success: false,
                Message: $"UpdateStart 方法体空间不足（需要至少 {PatchedVoidRetBody.Length} 字节，实际 {initial.UpdateStartMethod.TotalBodyCapacity} 字节）。",
                BeforeSha256: initial.Sha256,
                AfterSha256: initial.Sha256,
                BackupPath: null,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: initial
            );
        }

        byte[] patchedBytes = File.ReadAllBytes(exePath);

        if (needPatchDownloadGate)
        {
            Buffer.BlockCopy(PatchedBoolTrueBody, 0, patchedBytes, initial.HasDeveloperKeyMethod.FileOffset, PatchedBoolTrueBody.Length);
        }

        if (needPatchUpdateStart)
        {
            Buffer.BlockCopy(PatchedVoidRetBody, 0, patchedBytes, initial.UpdateStartMethod!.FileOffset, PatchedVoidRetBody.Length);
        }

        // 写盘前在内存中用 PEReader 反向校验修补后的 IL 与异常区
        string afterSha256 = ComputeSha256Hex(patchedBytes);
        InspectResult verified = InspectBytes(patchedBytes, exePath, initial.FileVersion, afterSha256, initial.BackupExists || options.CreateBackup);

        if (verified.HasDeveloperKeyMethod is null || !verified.HasDeveloperKeyMethod.IsPatched)
        {
            throw new InvalidOperationException("内存校验失败：修补后的 get_HasDeveloperKey IL 未通过验证，已中止写入磁盘。");
        }

        if (options.DisableAutoUpdate && verified.UpdateStartMethod is not null && !verified.UpdateStartMethod.IsPatched)
        {
            throw new InvalidOperationException("内存校验失败：修补后的 UpdateStart IL 未通过验证，已中止写入磁盘。");
        }

        string? backupPath = exePath + ".bak";
        if (options.CreateBackup)
        {
            if (!File.Exists(backupPath))
            {
                File.Copy(exePath, backupPath, overwrite: false);
            }
        }
        else if (!File.Exists(backupPath))
        {
            backupPath = null;
        }

        WriteFileSafely(exePath, patchedBytes);
        InspectResult afterInspect = Inspect(exePath);

        return new PatchResult(
            Success: true,
            Message: "补丁应用成功，已恢复 PCL2 游戏下载与整合包安装功能。",
            BeforeSha256: initial.Sha256,
            AfterSha256: afterInspect.Sha256,
            BackupPath: backupPath,
            ModifiedDownloadGate: needPatchDownloadGate,
            ModifiedUpdateStart: needPatchUpdateStart,
            InspectAfter: afterInspect
        );
    }

    public static PatchResult RestoreBackup(string exePath)
    {
        string backupPath = exePath + ".bak";
        if (!File.Exists(backupPath))
        {
            InspectResult current = Inspect(exePath);
            return new PatchResult(
                Success: false,
                Message: $"未找到备份文件：{backupPath}",
                BeforeSha256: current.Sha256,
                AfterSha256: current.Sha256,
                BackupPath: null,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: current
            );
        }

        InspectResult before = Inspect(exePath);
        InspectResult backupInspect = Inspect(backupPath);
        if (backupInspect.Status == PatchStatus.Unsupported)
        {
            return new PatchResult(
                Success: false,
                Message: $"备份文件不是有效的 PCL2 程序集：{backupInspect.DiagnosticMessage}",
                BeforeSha256: before.Sha256,
                AfterSha256: before.Sha256,
                BackupPath: backupPath,
                ModifiedDownloadGate: false,
                ModifiedUpdateStart: false,
                InspectAfter: before
            );
        }

        byte[] backupBytes = File.ReadAllBytes(backupPath);
        WriteFileSafely(exePath, backupBytes);
        InspectResult after = Inspect(exePath);

        return new PatchResult(
            Success: true,
            Message: "已从 .bak 备份成功还原原始 PCL2 可执行文件。",
            BeforeSha256: before.Sha256,
            AfterSha256: after.Sha256,
            BackupPath: backupPath,
            ModifiedDownloadGate: false,
            ModifiedUpdateStart: false,
            InspectAfter: after
        );
    }

    private static InspectResult InspectBytes(
        byte[] bytes,
        string exePath,
        string fileVersion,
        string sha256,
        bool backupExists)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var pe = new PEReader(ms);
            if (!pe.HasMetadata)
            {
                return Unsupported(exePath, fileVersion, bytes.LongLength, sha256, backupExists, "目标文件不是有效的 .NET 程序集（缺少 CLR 元数据）。");
            }

            MetadataReader md = pe.GetMetadataReader();
            TypeDefinitionHandle modSecretHandle = FindType(md, "PCL", "ModSecret");
            if (modSecretHandle.IsNil)
            {
                return Unsupported(exePath, fileVersion, bytes.LongLength, sha256, backupExists, "未找到 PCL.ModSecret 类型，目标文件可能不是 PCL2 或已被加壳混淆。");
            }

            TypeDefinition modSecret = md.GetTypeDefinition(modSecretHandle);
            MethodLocation? hasDevKey = FindAndInspectMethod(
                bytes, pe, md, modSecret, "get_HasDeveloperKey", SigStaticFuncBool, ExpectedBoolTrueIl);
            MethodLocation? updateStart = FindAndInspectMethod(
                bytes, pe, md, modSecret, "UpdateStart", SigStaticActionBool, ExpectedVoidRetIl);

            if (hasDevKey is null)
            {
                bool hasLegacyRestrict = HasLiteralField(md, modSecret, "RestrictMcDownload");
                if (hasLegacyRestrict)
                {
                    return new InspectResult(
                        ExePath: exePath,
                        FileVersion: fileVersion,
                        FileSize: bytes.LongLength,
                        Sha256: sha256,
                        Status: PatchStatus.LegacyRestrictConst,
                        DiagnosticMessage: "检测到旧版 2.99.0.0/2.99.0.1 的编译期常量 RestrictMcDownload（相关分支已在编译期裁剪），建议先升级至 2.99.1.0+ 后再使用本补丁。",
                        HasDeveloperKeyMethod: null,
                        UpdateStartMethod: updateStart,
                        Callers: [],
                        BackupExists: backupExists
                    );
                }

                return Unsupported(
                    exePath,
                    fileVersion,
                    bytes.LongLength,
                    sha256,
                    backupExists,
                    "未在 PCL.ModSecret 中找到签名匹配的 get_HasDeveloperKey() -> Boolean 方法。");
            }

            IReadOnlyList<string> callers = FindMethodCallers(pe, md, hasDevKey.Token);
            PatchStatus status = hasDevKey.IsPatched ? PatchStatus.Patched : PatchStatus.Unpatched;
            string message = hasDevKey.IsPatched
                ? $"游戏下载限制已解除（共 {callers.Count} 处调用点已生效）。"
                : $"检测到 HasDeveloperKey 运行时下载限制（未修补，共 {callers.Count} 处受限调用点）。";

            return new InspectResult(
                ExePath: exePath,
                FileVersion: fileVersion,
                FileSize: bytes.LongLength,
                Sha256: sha256,
                Status: status,
                DiagnosticMessage: message,
                HasDeveloperKeyMethod: hasDevKey,
                UpdateStartMethod: updateStart,
                Callers: callers,
                BackupExists: backupExists
            );
        }
        catch (BadImageFormatException ex)
        {
            return Unsupported(exePath, fileVersion, bytes.LongLength, sha256, backupExists, $"PE/CLI 格式无效：{ex.Message}");
        }
    }

    private static InspectResult Unsupported(
        string exePath,
        string fileVersion,
        long fileSize,
        string sha256,
        bool backupExists,
        string reason) =>
        new(
            ExePath: exePath,
            FileVersion: fileVersion,
            FileSize: fileSize,
            Sha256: sha256,
            Status: PatchStatus.Unsupported,
            DiagnosticMessage: reason,
            HasDeveloperKeyMethod: null,
            UpdateStartMethod: null,
            Callers: [],
            BackupExists: backupExists
        );

    private static TypeDefinitionHandle FindType(MetadataReader md, string targetNs, string targetName)
    {
        foreach (TypeDefinitionHandle handle in md.TypeDefinitions)
        {
            TypeDefinition td = md.GetTypeDefinition(handle);
            if (md.GetString(td.Namespace) == targetNs && md.GetString(td.Name) == targetName)
            {
                return handle;
            }
        }
        return default;
    }

    private static bool HasLiteralField(MetadataReader md, TypeDefinition typeDef, string fieldName)
    {
        foreach (FieldDefinitionHandle fh in typeDef.GetFields())
        {
            FieldDefinition fd = md.GetFieldDefinition(fh);
            if (md.GetString(fd.Name) == fieldName && fd.Attributes.HasFlag(FieldAttributes.Literal))
            {
                return true;
            }
        }
        return false;
    }

    private static MethodLocation? FindAndInspectMethod(
        byte[] bytes,
        PEReader pe,
        MetadataReader md,
        TypeDefinition declaringType,
        string methodName,
        byte[] expectedSignature,
        byte[] expectedPatchedIl)
    {
        foreach (MethodDefinitionHandle mh in declaringType.GetMethods())
        {
            MethodDefinition m = md.GetMethodDefinition(mh);
            if (md.GetString(m.Name) != methodName)
            {
                continue;
            }

            if (!m.Attributes.HasFlag(MethodAttributes.Static) || m.RelativeVirtualAddress == 0)
            {
                continue;
            }

            byte[] sigBytes = md.GetBlobBytes(m.Signature);
            if (!sigBytes.AsSpan().SequenceEqual(expectedSignature))
            {
                continue;
            }

            int rva = m.RelativeVirtualAddress;
            int fileOffset = RvaToFileOffset(pe.PEHeaders, rva);
            var (isTiny, totalCapacity) = ParseMethodHeader(bytes, fileOffset);
            MethodBodyBlock body = pe.GetMethodBody(rva);
            byte[] ilBytes = body.GetILBytes() ?? [];

            bool isPatched = body.ExceptionRegions.Length == 0 && ilBytes.AsSpan().SequenceEqual(expectedPatchedIl);
            string ilHex = BitConverter.ToString(ilBytes.Take(Math.Min(16, ilBytes.Length)).ToArray());
            if (ilBytes.Length > 16)
            {
                ilHex += $"... (共 {ilBytes.Length} 字节)";
            }

            return new MethodLocation(
                MethodName: methodName,
                Token: MetadataTokens.GetToken(mh),
                Rva: rva,
                FileOffset: fileOffset,
                TotalBodyCapacity: totalCapacity,
                IsTiny: isTiny,
                CurrentIlHex: ilHex,
                IsPatched: isPatched
            );
        }

        return null;
    }

    private static int RvaToFileOffset(PEHeaders headers, int rva)
    {
        foreach (SectionHeader sec in headers.SectionHeaders)
        {
            int secStart = sec.VirtualAddress;
            int secSize = Math.Max(sec.VirtualSize, sec.SizeOfRawData);
            if (rva >= secStart && rva < secStart + secSize)
            {
                return sec.PointerToRawData + (rva - secStart);
            }
        }
        throw new InvalidOperationException($"无法将 RVA 0x{rva:X} 映射到 PE 文件偏移。");
    }

    private static (bool IsTiny, int TotalCapacity) ParseMethodHeader(byte[] bytes, int fileOffset)
    {
        byte flags = bytes[fileOffset];
        int kind = flags & 0x03;
        if (kind == 0x02)
        {
            int codeSize = flags >> 2;
            return (true, 1 + codeSize);
        }

        if (kind == 0x03)
        {
            ushort fatFlags = BitConverter.ToUInt16(bytes, fileOffset);
            int headerSize = ((fatFlags >> 12) & 0x0F) * 4;
            int codeSize = BitConverter.ToInt32(bytes, fileOffset + 4);
            return (false, headerSize + codeSize);
        }

        throw new InvalidDataException($"在文件偏移 0x{fileOffset:X} 处遇到未知的 ECMA-335 方法头标志：0x{flags:X2}");
    }

    private static IReadOnlyList<string> FindMethodCallers(PEReader pe, MetadataReader md, int targetMethodToken)
    {
        var callers = new List<string>();
        byte b0 = (byte)(targetMethodToken & 0xFF);
        byte b1 = (byte)((targetMethodToken >> 8) & 0xFF);
        byte b2 = (byte)((targetMethodToken >> 16) & 0xFF);
        byte b3 = (byte)((targetMethodToken >> 24) & 0xFF);

        foreach (TypeDefinitionHandle th in md.TypeDefinitions)
        {
            TypeDefinition td = md.GetTypeDefinition(th);
            string ns = md.GetString(td.Namespace);
            string typeName = md.GetString(td.Name);
            string fullType = string.IsNullOrEmpty(ns) ? typeName : $"{ns}.{typeName}";

            foreach (MethodDefinitionHandle mh in td.GetMethods())
            {
                MethodDefinition m = md.GetMethodDefinition(mh);
                if (m.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                byte[]? il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes();
                if (il is null)
                {
                    continue;
                }
                for (int i = 0; i <= il.Length - 5; i++)
                {
                    if (il[i] == 0x28 && il[i + 1] == b0 && il[i + 2] == b1 && il[i + 3] == b2 && il[i + 4] == b3)
                    {
                        callers.Add($"{fullType}::{md.GetString(m.Name)}");
                        break;
                    }
                }
            }
        }

        return callers;
    }

    private static void WriteFileSafely(string targetPath, byte[] content)
    {
        string tempPath = targetPath + ".patch.tmp";
        try
        {
            File.WriteAllBytes(tempPath, content);
            File.Copy(tempPath, targetPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"无法写入目标文件（请确认 PCL2 已完全关闭且当前账户具有写入权限）：{ex.Message}", ex);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* 清理临时文件失败不影响主流程 */ }
            }
        }
    }

    private static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string GetVersionString(string exePath)
    {
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
        return info.FileVersion ?? info.ProductVersion ?? "未知";
    }
}
