using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CodexHarbor
{
    internal static class Program
    {
        private const string ToolName = "codex-harbor";
        private const string ToolVersion = "1.0.0";
        private const string ManifestName = "patch-manifest.json";
        private const string LauncherName = "CodexHarbor.exe";
        private const string ShortcutName = "Codex Harbor（第三方模型）.lnk";
        private const int BlockSize = 4 * 1024 * 1024;

        private static readonly Regex GateRegex = new Regex(
            @"return 0===([A-Za-z_$][A-Za-z0-9_$]*)\.length\|\|!\1\.every\(\(\{windowMinutes:([A-Za-z_$][A-Za-z0-9_$]*),resetsAt:([A-Za-z_$][A-Za-z0-9_$]*)\}\)=>([A-Za-z_$][A-Za-z0-9_$]*)\.some\(([A-Za-z_$][A-Za-z0-9_$]*)=>\5\.windowMinutes===\2&&\5\.resetsAt===\3\)\)",
            RegexOptions.CultureInvariant);

        private static readonly Regex ExeIntegrityRegex = new Regex(
            "\"file\"\\s*:\\s*\"resources\\\\\\\\webview\\.asar\"[^{}]*?\"value\"\\s*:\\s*\"([0-9a-fA-F]{64})\"",
            RegexOptions.CultureInvariant);

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0 || IsHelp(args[0]))
                {
                    PrintHelp();
                    return 0;
                }

                string command = args[0].ToLowerInvariant();
                string destRoot = GetOption(args, "--dest") ?? GetDefaultDestRoot();
                bool force = HasFlag(args, "--force");
                bool noShortcut = HasFlag(args, "--no-shortcut");

                switch (command)
                {
                    case "install":
                        return Install(destRoot, force, noShortcut);
                    case "status":
                        return Status(destRoot);
                    case "verify":
                        return VerifyCommand(destRoot);
                    case "launch":
                        return Launch(destRoot);
                    case "uninstall":
                        return Uninstall(destRoot);
                    default:
                        throw new ToolException("未知命令：" + args[0] + "。运行 CodexHarbor.exe help 查看用法。");
                }
            }
            catch (ToolException ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                return 1;
            }
        }

        private static bool IsHelp(string value)
        {
            return value == "-h" || value == "--help" || value == "help";
        }

        private static void PrintHelp()
        {
            Console.WriteLine(ToolName + " " + ToolVersion);
            Console.WriteLine("Codex Desktop 第三方模型发送门槛本地补丁（零第三方运行时依赖）");
            Console.WriteLine();
            Console.WriteLine("用法:");
            Console.WriteLine("  CodexHarbor.exe install [--dest PATH] [--force] [--no-shortcut]");
            Console.WriteLine("  CodexHarbor.exe status  [--dest PATH]");
            Console.WriteLine("  CodexHarbor.exe verify  [--dest PATH]");
            Console.WriteLine("  CodexHarbor.exe launch  [--dest PATH]");
            Console.WriteLine("  CodexHarbor.exe uninstall [--dest PATH]");
            Console.WriteLine();
            Console.WriteLine("边界: 只移除客户端 usage-limit 发送门槛；OpenAI 服务器端额度与 429 限制不变。");
        }

        private static bool HasFlag(string[] args, string name)
        {
            return args.Any(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
        }

        private static string GetOption(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ToolException(name + " 缺少路径参数。");
                    }

                    return Path.GetFullPath(args[i + 1]);
                }
            }

            return null;
        }

        private static string GetDefaultDestRoot()
        {
            string configured = Environment.GetEnvironmentVariable("CODEX_HARBOR_DEST");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.GetFullPath(configured);
            }

            try
            {
                DriveInfo drive = new DriveInfo("D");
                if (drive.DriveType == DriveType.Fixed && drive.AvailableFreeSpace > 3L * 1024 * 1024 * 1024)
                {
                    return Path.Combine(drive.RootDirectory.FullName, "CodexHarbor");
                }
            }
            catch
            {
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexHarbor");
        }

        private static int Install(string destRoot, bool force, bool noShortcut)
        {
            InstalledCodex installed = FindInstalledCodex();
            Console.WriteLine("Codex Desktop: " + installed.Version);
            Console.WriteLine("目标目录: " + destRoot);

            Manifest manifest = TryLoadManifest(destRoot);
            bool current = manifest != null &&
                           manifest.SourceVersion == installed.Version &&
                           VerifyPatch(destRoot, manifest).Ok;

            if (current && !force)
            {
                Console.WriteLine("补丁已是最新，完整性校验通过。");
                CopyLauncher(destRoot);
                if (!noShortcut)
                {
                    TryCreateShortcut(destRoot);
                }
                return 0;
            }

            BuildPatch(installed, destRoot, force);
            CopyLauncher(destRoot);
            if (!noShortcut)
            {
                TryCreateShortcut(destRoot);
            }

            Console.WriteLine("安装完成。以后双击桌面快捷方式即可启动；Codex 更新后会自动重建补丁。");
            return 0;
        }

        private static int Status(string destRoot)
        {
            Console.WriteLine(ToolName + " " + ToolVersion);

            InstalledCodex installed = null;
            try
            {
                installed = FindInstalledCodex();
                Console.WriteLine("Codex Desktop: " + installed.Version + "  (" + installed.Location + ")");
            }
            catch (ToolException ex)
            {
                Console.WriteLine("Codex Desktop: 未找到（" + ex.Message + "）");
            }

            Manifest manifest = TryLoadManifest(destRoot);
            if (manifest == null)
            {
                Console.WriteLine("补丁副本: 不存在或没有可识别的清单");
                Console.WriteLine("快捷方式: " + (File.Exists(ShortcutPath()) ? ShortcutPath() : "未创建"));
                return 0;
            }

            Verification verification = VerifyPatch(destRoot, manifest);
            Console.WriteLine("补丁副本: " + destRoot + "  版本=" + manifest.SourceVersion);
            Console.WriteLine("补丁文件: " + manifest.PatchedFile);
            Console.WriteLine("完整性校验: " + (verification.Ok ? "通过" : "失败 — " + verification.Message));

            if (installed != null && installed.Version != manifest.SourceVersion)
            {
                Console.WriteLine("更新状态: Codex 已更新到 " + installed.Version + "，下次 launch 会自动重建");
            }
            else
            {
                Console.WriteLine("更新状态: 最新");
            }

            List<int> pids = FindRunningPids(destRoot);
            Console.WriteLine("补丁副本运行中: " + (pids.Count == 0 ? "无" : string.Join(", ", pids)));
            Console.WriteLine("快捷方式: " + (File.Exists(ShortcutPath()) ? ShortcutPath() : "未创建"));
            return verification.Ok ? 0 : 2;
        }

        private static int VerifyCommand(string destRoot)
        {
            Manifest manifest = TryLoadManifest(destRoot);
            if (manifest == null)
            {
                throw new ToolException("没有找到可识别的 " + ManifestName + "。");
            }

            Verification verification = VerifyPatch(destRoot, manifest);
            Console.WriteLine(verification.Ok ? "PASS" : "FAIL: " + verification.Message);
            return verification.Ok ? 0 : 2;
        }

        private static int Launch(string destRoot)
        {
            InstalledCodex installed = FindInstalledCodex();
            Manifest manifest = TryLoadManifest(destRoot);
            Verification verification = manifest == null
                ? new Verification(false, "补丁不存在")
                : VerifyPatch(destRoot, manifest);

            List<int> running = FindRunningPids(destRoot);
            if (running.Count > 0 && (manifest == null || !verification.Ok || manifest.SourceVersion != installed.Version))
            {
                throw new ToolException("旧补丁副本正在运行，请先关闭它，再重新双击快捷方式。");
            }

            if (running.Count > 0)
            {
                Console.WriteLine("补丁版 Codex 已在运行。");
                return 0;
            }

            if (!verification.Ok || manifest.SourceVersion != installed.Version)
            {
                Console.WriteLine("检测到需要重建补丁...");
                BuildPatch(installed, destRoot, false);
                CopyLauncher(destRoot);
            }

            string exe = Path.Combine(destRoot, "app", "ChatGPT.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false
            });
            Console.WriteLine("已启动: " + exe);
            return 0;
        }

        private static int Uninstall(string destRoot)
        {
            destRoot = Path.GetFullPath(destRoot);
            ValidateUninstallTarget(destRoot);

            Manifest manifest = TryLoadManifest(destRoot);
            if (manifest == null)
            {
                throw new ToolException("目标目录没有可识别的补丁清单，已拒绝删除。");
            }

            List<int> pids = FindRunningPids(destRoot);
            if (pids.Count > 0)
            {
                StopPids(pids);
            }

            string shortcut = ShortcutPath();
            if (File.Exists(shortcut) &&
                ShortcutTargets(shortcut).IndexOf(destRoot, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                File.Delete(shortcut);
                Console.WriteLine("已删除快捷方式。");
            }

            Directory.Delete(destRoot, true);
            Console.WriteLine("已卸载补丁；原始 Codex Desktop 未受影响。");
            return 0;
        }

        private static void ValidateUninstallTarget(string destRoot)
        {
            string root = Path.GetPathRoot(destRoot);
            if (string.IsNullOrEmpty(root) ||
                string.Equals(Path.GetFullPath(destRoot), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException("拒绝删除磁盘根目录。");
            }

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.Equals(Path.GetFullPath(destRoot), Path.GetFullPath(profile), StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolException("拒绝删除用户主目录。");
            }

            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(destRoot)), Path.GetFullPath(destRoot), StringComparison.OrdinalIgnoreCase) &&
                !Directory.Exists(destRoot))
            {
                return;
            }
        }

        private static void BuildPatch(InstalledCodex installed, string destRoot, bool stopRunning)
        {
            destRoot = Path.GetFullPath(destRoot);
            string appRoot = Path.Combine(destRoot, "app");
            string staging = Path.Combine(destRoot, ".staging-" + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(destRoot, ".backup");

            List<int> running = FindRunningPids(destRoot);
            if (running.Count > 0)
            {
                if (!stopRunning)
                {
                    throw new ToolException("补丁副本正在运行，请先关闭它（或使用 install --force）。");
                }

                Console.WriteLine("正在关闭旧补丁副本...");
                StopPids(running);
            }

            Directory.CreateDirectory(destRoot);
            DeleteIfExists(staging);
            DeleteIfExists(backup);

            try
            {
                Console.WriteLine("复制 Codex Desktop " + installed.Version + " 到临时目录...");
                Robocopy(installed.AppDirectory, staging);

                string asarPath = Path.Combine(staging, "resources", "webview.asar");
                string exePath = Path.Combine(staging, "ChatGPT.exe");
                if (!File.Exists(asarPath) || !File.Exists(exePath))
                {
                    throw new ToolException("复制结果不完整，已放弃本次构建。");
                }

                Console.WriteLine("定位并移除 usage-limit 发送门槛...");
                PatchResult patch = PatchAsar(asarPath);
                Console.WriteLine("修正 Electron 双层完整性校验...");
                PatchExe(exePath, patch.HeaderSha256);

                string manifestJson = CreateManifest(installed, destRoot, patch, exePath);
                Verification verification = VerifyBuiltPatch(staging, patch, exePath);
                if (!verification.Ok)
                {
                    throw new ToolException("构建自检失败：" + verification.Message);
                }

                if (Directory.Exists(appRoot))
                {
                    Directory.Move(appRoot, backup);
                }

                try
                {
                    Directory.Move(staging, appRoot);
                }
                catch
                {
                    if (Directory.Exists(backup) && !Directory.Exists(appRoot))
                    {
                        Directory.Move(backup, appRoot);
                    }
                    throw;
                }

                string manifestPath = Path.Combine(destRoot, ManifestName);
                string manifestTemp = manifestPath + ".tmp";
                try
                {
                    File.WriteAllText(manifestTemp, manifestJson, new UTF8Encoding(false));
                    File.Copy(manifestTemp, manifestPath, true);
                    File.Delete(manifestTemp);
                }
                catch
                {
                    DeleteIfExists(appRoot);
                    if (Directory.Exists(backup) && !Directory.Exists(appRoot))
                    {
                        Directory.Move(backup, appRoot);
                    }
                    throw;
                }

                if (Directory.Exists(backup))
                {
                    Directory.Delete(backup, true);
                }

                Console.WriteLine("补丁构建完成: " + appRoot);
            }
            finally
            {
                DeleteIfExists(staging);
            }
        }

        private static PatchResult PatchAsar(string asarPath)
        {
            AsarHeader header = ReadAsarHeader(asarPath);
            Dictionary<string, object> tree = ParseJson(header.JsonText);
            List<LeafEntry> leaves = EnumerateLeaves(tree, "").ToList();
            Encoding latin1 = Encoding.GetEncoding(28591);
            List<PatchCandidate> candidates = new List<PatchCandidate>();

            foreach (LeafEntry leaf in leaves)
            {
                if (!leaf.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long size = GetLong(leaf.Meta, "size");
                if (size <= 0 || size > 64L * 1024 * 1024)
                {
                    continue;
                }

                byte[] data = ReadRange(asarPath, header.DataOffset + GetLong(leaf.Meta, "offset"), size);
                string text = latin1.GetString(data);
                if (text.IndexOf("usage-limit", StringComparison.Ordinal) < 0 ||
                    text.IndexOf("rate_limit?.allowed!==!1", StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                MatchCollection matches = GateRegex.Matches(text);
                if (matches.Count == 1)
                {
                    candidates.Add(new PatchCandidate(leaf, data, matches[0]));
                }
            }

            if (candidates.Count == 0)
            {
                throw new ToolException("没有找到可唯一匹配的 usage-limit 门槛代码；Codex 结构可能已变化，未做任何修改。");
            }

            if (candidates.Count > 1)
            {
                throw new ToolException("门槛代码匹配不唯一（" + candidates.Count + " 处），为避免误改已中止。");
            }

            PatchCandidate candidate = candidates[0];
            Integrity oldIntegrity = ReadIntegrity(candidate.Leaf.Meta);
            VerifyIntegrity(candidate.Data, oldIntegrity);

            byte[] replacement = Encoding.ASCII.GetBytes("return !1");
            byte[] patchedData = (byte[])candidate.Data.Clone();
            int start = candidate.Match.Index;
            int length = candidate.Match.Length;
            if (length < replacement.Length)
            {
                throw new ToolException("内部错误：补丁片段过短。");
            }

            Buffer.BlockCopy(replacement, 0, patchedData, start, replacement.Length);
            for (int i = start + replacement.Length; i < start + length; i++)
            {
                patchedData[i] = 0x20;
            }

            Integrity newIntegrity = ComputeIntegrity(patchedData, oldIntegrity.BlockSize);
            string originalFileHash = Sha256Hex(candidate.Data);
            string patchedFileHash = Sha256Hex(patchedData);
            if (oldIntegrity.Hash != originalFileHash)
            {
                throw new ToolException("原始 JS 文件哈希与 asar 清单不一致，已中止。");
            }

            byte[] updatedHeader;
            bool headerPatchedInPlace = TryPatchHeaderInPlace(
                asarPath,
                candidate.Leaf.Path,
                oldIntegrity,
                newIntegrity,
                out updatedHeader);

            if (headerPatchedInPlace)
            {
                using (FileStream stream = new FileStream(asarPath, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    stream.Seek(header.DataOffset + GetLong(candidate.Leaf.Meta, "offset"), SeekOrigin.Begin);
                    stream.Write(patchedData, 0, patchedData.Length);
                    stream.Seek(16, SeekOrigin.Begin);
                    stream.Write(updatedHeader, 0, updatedHeader.Length);
                }
            }
            else
            {
                updatedHeader = RebuildAsar(asarPath, header, tree, candidate.Leaf.Path, oldIntegrity, newIntegrity, patchedData);
            }

            return new PatchResult
            {
                PatchedFile = candidate.Leaf.Path,
                FileOffset = GetLong(candidate.Leaf.Meta, "offset"),
                FileSize = candidate.Data.LongLength,
                OriginalFileSha256 = originalFileHash,
                PatchedFileSha256 = patchedFileHash,
                OriginalHeaderSha256 = header.HeaderSha256,
                HeaderSha256 = Sha256Hex(updatedHeader)
            };
        }

        private static bool TryPatchHeaderInPlace(
            string asarPath,
            string patchedPath,
            Integrity oldIntegrity,
            Integrity newIntegrity,
            out byte[] updatedHeader)
        {
            AsarHeader header = ReadAsarHeader(asarPath);
            updatedHeader = (byte[])header.HeaderBytes.Clone();
            Encoding latin1 = Encoding.GetEncoding(28591);
            string text = latin1.GetString(updatedHeader);
            List<KeyValuePair<string, string>> replacements = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(oldIntegrity.Hash, newIntegrity.Hash)
            };

            for (int i = 0; i < oldIntegrity.Blocks.Length; i++)
            {
                if (oldIntegrity.Blocks[i] != newIntegrity.Blocks[i])
                {
                    replacements.Add(new KeyValuePair<string, string>(oldIntegrity.Blocks[i], newIntegrity.Blocks[i]));
                }
            }

            foreach (KeyValuePair<string, string> pair in replacements)
            {
                int count = CountOccurrences(text, pair.Key);
                if (count != 1)
                {
                    return false;
                }

                int index = text.IndexOf(pair.Key, StringComparison.Ordinal);
                byte[] oldValue = Encoding.ASCII.GetBytes(pair.Key);
                byte[] newValue = Encoding.ASCII.GetBytes(pair.Value);
                Buffer.BlockCopy(newValue, 0, updatedHeader, index, newValue.Length);
                text = latin1.GetString(updatedHeader);
            }

            Dictionary<string, object> checkTree = ParseJson(latin1.GetString(updatedHeader));
            LeafEntry leaf = FindLeaf(checkTree, patchedPath);
            if (leaf == null)
            {
                return false;
            }

            Integrity got = ReadIntegrity(leaf.Meta);
            if (got.Hash != newIntegrity.Hash || !got.Blocks.SequenceEqual(newIntegrity.Blocks))
            {
                return false;
            }

            return true;
        }

        private static byte[] RebuildAsar(
            string asarPath,
            AsarHeader oldHeader,
            Dictionary<string, object> tree,
            string patchedPath,
            Integrity oldIntegrity,
            Integrity newIntegrity,
            byte[] patchedData)
        {
            LeafEntry leaf = FindLeaf(tree, patchedPath);
            if (leaf == null)
            {
                throw new ToolException("内部错误：找不到待更新的 asar 节点。");
            }

            Dictionary<string, object> integrityObject = leaf.Meta["integrity"] as Dictionary<string, object>;
            if (integrityObject == null)
            {
                throw new ToolException("内部错误：asar 节点缺少 integrity。");
            }

            integrityObject["hash"] = newIntegrity.Hash;
            integrityObject["blockSize"] = newIntegrity.BlockSize;
            integrityObject["blocks"] = newIntegrity.Blocks.Cast<object>().ToArray();

            JavaScriptSerializer serializer = CreateSerializer();
            string json = serializer.Serialize(tree);
            byte[] jsonBytes = new UTF8Encoding(false).GetBytes(json);
            int dataOffset = (16 + jsonBytes.Length + 3) & ~3;
            byte[] rebuiltHeader = BuildAsarHeader(jsonBytes, dataOffset);
            string temp = asarPath + ".rebuilt";

            using (FileStream output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                output.Write(rebuiltHeader, 0, rebuiltHeader.Length);
                using (FileStream input = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    input.Seek(oldHeader.DataOffset, SeekOrigin.Begin);
                    CopyStream(input, output);
                }
            }

            File.Delete(asarPath);
            File.Move(temp, asarPath);

            AsarHeader check = ReadAsarHeader(asarPath);
            LeafEntry checkedLeaf = FindLeaf(ParseJson(check.JsonText), patchedPath);
            Integrity checkedIntegrity = ReadIntegrity(checkedLeaf.Meta);
            byte[] checkedData = ReadRange(
                asarPath,
                check.DataOffset + GetLong(checkedLeaf.Meta, "offset"),
                GetLong(checkedLeaf.Meta, "size"));
            if (checkedIntegrity.Hash != Sha256Hex(checkedData) ||
                !checkedIntegrity.Blocks.SequenceEqual(newIntegrity.Blocks))
            {
                throw new ToolException("asar 重建回读校验失败。");
            }

            return rebuiltHeader;
        }

        private static byte[] BuildAsarHeader(byte[] jsonBytes, int dataOffset)
        {
            int headerLength = dataOffset - 16;
            byte[] header = new byte[dataOffset];
            WriteUInt32(header, 0, 4);
            WriteUInt32(header, 4, (uint)(dataOffset - 8));
            WriteUInt32(header, 8, (uint)(dataOffset - 12));
            WriteUInt32(header, 12, (uint)jsonBytes.Length);
            Buffer.BlockCopy(jsonBytes, 0, header, 16, jsonBytes.Length);
            return header;
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }
            Buffer.BlockCopy(bytes, 0, buffer, offset, 4);
        }

        private static int CountOccurrences(string text, string value)
        {
            int count = 0;
            int start = 0;
            while (start < text.Length)
            {
                int index = text.IndexOf(value, start, StringComparison.Ordinal);
                if (index < 0)
                {
                    break;
                }
                count++;
                start = index + value.Length;
            }
            return count;
        }

        private static void PatchExe(string exePath, string headerSha256)
        {
            byte[] data = File.ReadAllBytes(exePath);
            Encoding latin1 = Encoding.GetEncoding(28591);
            string text = latin1.GetString(data);
            MatchCollection matches = ExeIntegrityRegex.Matches(text);
            if (matches.Count != 1)
            {
                throw new ToolException("ChatGPT.exe 中 webview.asar 完整性记录数量为 " + matches.Count + "（应为 1）。");
            }

            Match match = matches[0];
            byte[] replacement = Encoding.ASCII.GetBytes(headerSha256.ToLowerInvariant());
            Buffer.BlockCopy(replacement, 0, data, match.Groups[1].Index, replacement.Length);
            File.WriteAllBytes(exePath, data);
        }

        private static Verification VerifyPatch(string destRoot, Manifest manifest)
        {
            try
            {
                string appRoot = Path.Combine(destRoot, "app");
                string asarPath = Path.Combine(appRoot, "resources", "webview.asar");
                string exePath = Path.Combine(appRoot, "ChatGPT.exe");
                if (!File.Exists(asarPath) || !File.Exists(exePath))
                {
                    return new Verification(false, "补丁文件缺失");
                }

                AsarHeader header = ReadAsarHeader(asarPath);
                if (header.HeaderSha256 != manifest.HeaderSha256)
                {
                    return new Verification(false, "asar header 哈希不匹配");
                }

                Dictionary<string, object> tree = ParseJson(header.JsonText);
                LeafEntry leaf = FindLeaf(tree, manifest.PatchedFile);
                if (leaf == null)
                {
                    return new Verification(false, "找不到补丁文件节点");
                }

                long size = GetLong(leaf.Meta, "size");
                byte[] data = ReadRange(asarPath, header.DataOffset + GetLong(leaf.Meta, "offset"), size);
                if (Sha256Hex(data) != manifest.PatchedFileSha256)
                {
                    return new Verification(false, "补丁 JS 文件哈希不匹配");
                }

                string text = Encoding.GetEncoding(28591).GetString(data);
                if (text.IndexOf("return !1", StringComparison.Ordinal) < 0)
                {
                    return new Verification(false, "补丁标记缺失");
                }

                string exeHash = Sha256Hex(File.ReadAllBytes(exePath));
                if (exeHash != manifest.PatchedExeSha256)
                {
                    return new Verification(false, "ChatGPT.exe 哈希不匹配");
                }

                string exeText = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(exePath));
                Match exeMatch = ExeIntegrityRegex.Match(exeText);
                if (!exeMatch.Success ||
                    !string.Equals(exeMatch.Groups[1].Value, manifest.HeaderSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new Verification(false, "exe 内嵌 asar 哈希不匹配");
                }

                return new Verification(true, "OK");
            }
            catch (Exception ex)
            {
                return new Verification(false, ex.Message);
            }
        }

        private static Verification VerifyBuiltPatch(string appRoot, PatchResult patch, string exePath)
        {
            string asarPath = Path.Combine(appRoot, "resources", "webview.asar");
            AsarHeader header = ReadAsarHeader(asarPath);
            if (header.HeaderSha256 != patch.HeaderSha256)
            {
                return new Verification(false, "header 哈希不一致");
            }

            LeafEntry leaf = FindLeaf(ParseJson(header.JsonText), patch.PatchedFile);
            byte[] data = ReadRange(
                asarPath,
                header.DataOffset + GetLong(leaf.Meta, "offset"),
                GetLong(leaf.Meta, "size"));
            if (Sha256Hex(data) != patch.PatchedFileSha256)
            {
                return new Verification(false, "补丁文件哈希不一致");
            }

            if (Sha256Hex(File.ReadAllBytes(exePath)) == null)
            {
                return new Verification(false, "exe 读取失败");
            }

            return new Verification(true, "OK");
        }

        private static string CreateManifest(
            InstalledCodex installed,
            string destRoot,
            PatchResult patch,
            string exePath)
        {
            Dictionary<string, object> manifest = new Dictionary<string, object>
            {
                { "tool", ToolName },
                { "toolVersion", ToolVersion },
                { "schema", 1 },
                { "sourceVersion", installed.Version },
                { "sourceLocation", installed.Location },
                { "destRoot", destRoot },
                { "patchedAt", DateTimeOffset.Now.ToString("o") },
                { "patchedFile", patch.PatchedFile },
                { "fileOffset", patch.FileOffset },
                { "fileSize", patch.FileSize },
                { "originalFileSha256", patch.OriginalFileSha256 },
                { "patchedFileSha256", patch.PatchedFileSha256 },
                { "originalHeaderSha256", patch.OriginalHeaderSha256 },
                { "headerSha256", patch.HeaderSha256 },
                { "patchedExeSha256", Sha256Hex(File.ReadAllBytes(exePath)) }
            };
            return CreateSerializer().Serialize(manifest);
        }

        private static Manifest TryLoadManifest(string destRoot)
        {
            string path = Path.Combine(destRoot, ManifestName);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                Dictionary<string, object> data = ParseJson(File.ReadAllText(path, Encoding.UTF8));
                if (!string.Equals(GetString(data, "tool"), ToolName, StringComparison.Ordinal) ||
                    Convert.ToInt32(data["schema"], CultureInfo.InvariantCulture) != 1)
                {
                    return null;
                }

                return new Manifest
                {
                    SourceVersion = GetString(data, "sourceVersion"),
                    PatchedFile = GetString(data, "patchedFile"),
                    PatchedFileSha256 = GetString(data, "patchedFileSha256"),
                    HeaderSha256 = GetString(data, "headerSha256"),
                    PatchedExeSha256 = GetString(data, "patchedExeSha256")
                };
            }
            catch
            {
                return null;
            }
        }

        private static InstalledCodex FindInstalledCodex()
        {
            string script =
                "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " +
                "$p=Get-AppxPackage -Name 'OpenAI.Codex' -ErrorAction SilentlyContinue | " +
                "Sort-Object Version -Descending | Select-Object -First 1; " +
                "if($p){$p|Select-Object @{n='version';e={$_.Version.ToString()}},@{n='location';e={$_.InstallLocation}}|ConvertTo-Json -Compress}";
            try
            {
                string output = RunPowerShell(script);
                if (!string.IsNullOrWhiteSpace(output))
                {
                    Dictionary<string, object> data = ParseJson(output);
                    return CreateInstalled(GetString(data, "version"), GetString(data, "location"));
                }
            }
            catch
            {
            }

            string windowsApps = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "WindowsApps");
            try
            {
                string[] directories = Directory.GetDirectories(windowsApps, "OpenAI.Codex_*");
                List<InstalledCodex> found = new List<InstalledCodex>();
                foreach (string directory in directories)
                {
                    string name = Path.GetFileName(directory);
                    Match match = Regex.Match(name, @"^OpenAI\.Codex_([^_]+)_");
                    if (match.Success && File.Exists(Path.Combine(directory, "app", "ChatGPT.exe")))
                    {
                        found.Add(CreateInstalled(match.Groups[1].Value, directory));
                    }
                }

                if (found.Count > 0)
                {
                    return found.OrderByDescending(item => item.Version, StringComparer.OrdinalIgnoreCase).First();
                }
            }
            catch
            {
            }

            throw new ToolException("没有找到已安装的 Codex Desktop（OpenAI.Codex）。");
        }

        private static InstalledCodex CreateInstalled(string version, string location)
        {
            string appDirectory = Path.Combine(location, "app");
            if (!File.Exists(Path.Combine(appDirectory, "ChatGPT.exe")) ||
                !File.Exists(Path.Combine(appDirectory, "resources", "webview.asar")))
            {
                throw new ToolException("Codex 安装目录不完整：" + appDirectory);
            }

            return new InstalledCodex
            {
                Version = version,
                Location = location,
                AppDirectory = appDirectory
            };
        }

        private static string RunPowerShell(string script)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (Process process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(120000))
                {
                    process.Kill();
                    throw new ToolException("PowerShell 调用超时。");
                }
                if (process.ExitCode != 0)
                {
                    throw new ToolException("PowerShell 执行失败：" + (error + output).Trim());
                }
                return output.Trim();
            }
        }

        private static void Robocopy(string source, string destination)
        {
            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = "robocopy.exe",
                Arguments = Quote(source) + " " + Quote(destination) +
                            " /E /COPY:DAT /DCOPY:T /R:1 /W:1 /MT:8 /NFL /NDL /NJH /NJS /NP",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (Process process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(1800000))
                {
                    process.Kill();
                    throw new ToolException("robocopy 复制超时。");
                }
                if (process.ExitCode >= 8)
                {
                    throw new ToolException("robocopy 复制失败（exit " + process.ExitCode + "）：" +
                                            (error + output).Trim());
                }
            }
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static void CopyLauncher(string destRoot)
        {
            string source = System.Reflection.Assembly.GetEntryAssembly().Location;
            string target = Path.Combine(destRoot, LauncherName);
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            File.Copy(source, target, true);
        }

        private static string ShortcutPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                ShortcutName);
        }

        private static void CreateShortcut(string destRoot)
        {
            string exe = Path.Combine(destRoot, LauncherName);
            string appExe = Path.Combine(destRoot, "app", "ChatGPT.exe");
            string path = ShortcutPath();
            string hiddenCommand =
                "Start-Process -FilePath " + PowerShellQuote(exe) +
                " -ArgumentList 'launch' -WindowStyle Hidden";

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                throw new ToolException("无法创建桌面快捷方式（WScript.Shell 不可用）。");
            }

            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { path });
            Type shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "powershell.exe" });
            shortcutType.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[]
            {
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command " + PowerShellQuote(hiddenCommand)
            });
            shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { destRoot });
            shortcutType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { appExe + ",0" });
            shortcutType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[]
            {
                "Codex Harbor 第三方模型启动器"
            });
            shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);

            Console.WriteLine("桌面快捷方式: " + path);
        }

        private static void TryCreateShortcut(string destRoot)
        {
            try
            {
                CreateShortcut(destRoot);
            }
            catch (Exception ex)
            {
                Console.WriteLine("快捷方式创建失败（补丁仍可通过命令行启动）: " + ex.Message);
            }
        }

        private static string PowerShellQuote(string value)
        {
            return "'" + value.Replace("'", "''") + "'";
        }

        private static string ShortcutTargets(string shortcutPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { shortcutPath });
                object target = shortcut.GetType().InvokeMember(
                    "TargetPath",
                    System.Reflection.BindingFlags.GetProperty,
                    null,
                    shortcut,
                    null);
                object arguments = shortcut.GetType().InvokeMember(
                    "Arguments",
                    System.Reflection.BindingFlags.GetProperty,
                    null,
                    shortcut,
                    null);
                return Convert.ToString(target, CultureInfo.InvariantCulture) + " " +
                       Convert.ToString(arguments, CultureInfo.InvariantCulture);
            }
            catch
            {
                return "";
            }
        }

        private static List<int> FindRunningPids(string destRoot)
        {
            string prefix = Path.GetFullPath(destRoot);
            List<int> pids = new List<int>();
            foreach (Process process in Process.GetProcessesByName("ChatGPT"))
            {
                try
                {
                    string path = process.MainModule.FileName;
                    if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        pids.Add(process.Id);
                    }
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
            return pids;
        }

        private static void StopPids(IEnumerable<int> pids)
        {
            foreach (int pid in pids)
            {
                try
                {
                    Process process = Process.GetProcessById(pid);
                    process.Kill();
                    process.WaitForExit(5000);
                    process.Dispose();
                }
                catch
                {
                }
            }
        }

        private static void DeleteIfExists(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static AsarHeader ReadAsarHeader(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] prefix = ReadExactly(stream, 16);
                uint a = ToUInt32(prefix, 0);
                uint b = ToUInt32(prefix, 4);
                uint d = ToUInt32(prefix, 12);
                if (a != 4 || b < 12 || d == 0 || d > 64 * 1024 * 1024)
                {
                    throw new ToolException("asar 文件头格式异常。");
                }

                byte[] json = ReadExactly(stream, (int)d);
                long dataOffset = 8L + b;
                if (dataOffset < 16L + d)
                {
                    throw new ToolException("asar 数据偏移异常。");
                }

                return new AsarHeader
                {
                    HeaderBytes = json,
                    JsonText = Encoding.UTF8.GetString(json),
                    DataOffset = dataOffset,
                    HeaderSha256 = Sha256Hex(json)
                };
            }
        }

        private static Dictionary<string, object> ParseJson(string json)
        {
            object value = CreateSerializer().DeserializeObject(json);
            Dictionary<string, object> dictionary = value as Dictionary<string, object>;
            if (dictionary == null)
            {
                throw new ToolException("JSON 顶层不是对象。");
            }
            return dictionary;
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue,
                RecursionLimit = 1000
            };
        }

        private static IEnumerable<LeafEntry> EnumerateLeaves(Dictionary<string, object> node, string prefix)
        {
            Dictionary<string, object> files = node["files"] as Dictionary<string, object>;
            if (files == null)
            {
                yield break;
            }

            foreach (KeyValuePair<string, object> pair in files)
            {
                string path = prefix.Length == 0 ? pair.Key : prefix + "/" + pair.Key;
                Dictionary<string, object> meta = pair.Value as Dictionary<string, object>;
                if (meta == null)
                {
                    continue;
                }

                if (meta.ContainsKey("files"))
                {
                    foreach (LeafEntry child in EnumerateLeaves(meta, path))
                    {
                        yield return child;
                    }
                }
                else
                {
                    yield return new LeafEntry { Path = path, Meta = meta };
                }
            }
        }

        private static LeafEntry FindLeaf(Dictionary<string, object> tree, string path)
        {
            string[] parts = path.Split('/');
            Dictionary<string, object> current = tree;
            for (int i = 0; i < parts.Length; i++)
            {
                Dictionary<string, object> files = current["files"] as Dictionary<string, object>;
                if (files == null || !files.ContainsKey(parts[i]))
                {
                    return null;
                }

                Dictionary<string, object> next = files[parts[i]] as Dictionary<string, object>;
                if (next == null)
                {
                    return null;
                }

                if (i == parts.Length - 1)
                {
                    return new LeafEntry { Path = path, Meta = next };
                }
                current = next;
            }
            return null;
        }

        private static Integrity ReadIntegrity(Dictionary<string, object> meta)
        {
            Dictionary<string, object> value = meta["integrity"] as Dictionary<string, object>;
            if (value == null)
            {
                throw new ToolException("asar 节点缺少 integrity。");
            }

            object[] blocksValue = value["blocks"] as object[];
            if (blocksValue == null)
            {
                ArrayList blocksList = value["blocks"] as ArrayList;
                if (blocksList != null)
                {
                    blocksValue = blocksList.Cast<object>().ToArray();
                }
            }
            if (blocksValue == null)
            {
                throw new ToolException("asar integrity.blocks 格式异常。");
            }

            return new Integrity
            {
                Hash = Convert.ToString(value["hash"], CultureInfo.InvariantCulture).ToLowerInvariant(),
                BlockSize = GetLong(value, "blockSize"),
                Blocks = blocksValue.Select(item => Convert.ToString(item, CultureInfo.InvariantCulture).ToLowerInvariant()).ToArray()
            };
        }

        private static void VerifyIntegrity(byte[] data, Integrity integrity)
        {
            if (Sha256Hex(data) != integrity.Hash)
            {
                throw new ToolException("原始文件整体哈希与 asar integrity 不一致。");
            }

            string[] blocks = ComputeBlocks(data, integrity.BlockSize);
            if (!blocks.SequenceEqual(integrity.Blocks))
            {
                throw new ToolException("原始文件分块哈希与 asar integrity 不一致。");
            }
        }

        private static Integrity ComputeIntegrity(byte[] data, long blockSize)
        {
            return new Integrity
            {
                Hash = Sha256Hex(data),
                BlockSize = blockSize,
                Blocks = ComputeBlocks(data, blockSize)
            };
        }

        private static string[] ComputeBlocks(byte[] data, long blockSize)
        {
            if (blockSize <= 0 || blockSize > int.MaxValue)
            {
                throw new ToolException("asar integrity.blockSize 异常。");
            }

            int size = (int)blockSize;
            List<string> hashes = new List<string>();
            using (SHA256 sha = SHA256.Create())
            {
                for (int offset = 0; offset < data.Length; offset += size)
                {
                    int count = Math.Min(size, data.Length - offset);
                    hashes.Add(ToHex(sha.ComputeHash(data, offset, count)));
                }
            }
            if (hashes.Count == 0)
            {
                hashes.Add(Sha256Hex(new byte[0]));
            }
            return hashes.ToArray();
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(data));
            }
        }

        private static string ToHex(byte[] data)
        {
            StringBuilder builder = new StringBuilder(data.Length * 2);
            foreach (byte value in data)
            {
                builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        private static byte[] ReadRange(string path, long offset, long size)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                stream.Seek(offset, SeekOrigin.Begin);
                return ReadExactly(stream, checked((int)size));
            }
        }

        private static byte[] ReadExactly(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int current = stream.Read(buffer, read, count - read);
                if (current == 0)
                {
                    throw new EndOfStreamException();
                }
                read += current;
            }
            return buffer;
        }

        private static void CopyStream(Stream input, Stream output)
        {
            byte[] buffer = new byte[1024 * 1024];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }

        private static uint ToUInt32(byte[] data, int offset)
        {
            uint value = BitConverter.ToUInt32(data, offset);
            if (!BitConverter.IsLittleEndian)
            {
                byte[] copy = BitConverter.GetBytes(value);
                Array.Reverse(copy);
                value = BitConverter.ToUInt32(copy, 0);
            }
            return value;
        }

        private static long GetLong(Dictionary<string, object> data, string key)
        {
            if (!data.ContainsKey(key))
            {
                throw new ToolException("缺少字段：" + key);
            }
            return Convert.ToInt64(data[key], CultureInfo.InvariantCulture);
        }

        private static string GetString(Dictionary<string, object> data, string key)
        {
            if (!data.ContainsKey(key) || data[key] == null)
            {
                return "";
            }
            return Convert.ToString(data[key], CultureInfo.InvariantCulture);
        }

        private sealed class ToolException : Exception
        {
            public ToolException(string message) : base(message)
            {
            }
        }

        private sealed class InstalledCodex
        {
            public string Version;
            public string Location;
            public string AppDirectory;
        }

        private sealed class AsarHeader
        {
            public byte[] HeaderBytes;
            public string JsonText;
            public long DataOffset;
            public string HeaderSha256;
        }

        private sealed class LeafEntry
        {
            public string Path;
            public Dictionary<string, object> Meta;
        }

        private sealed class Integrity
        {
            public string Hash;
            public long BlockSize;
            public string[] Blocks;
        }

        private sealed class PatchCandidate
        {
            public PatchCandidate(LeafEntry leaf, byte[] data, Match match)
            {
                Leaf = leaf;
                Data = data;
                Match = match;
            }

            public LeafEntry Leaf;
            public byte[] Data;
            public Match Match;
        }

        private sealed class PatchResult
        {
            public string PatchedFile;
            public long FileOffset;
            public long FileSize;
            public string OriginalFileSha256;
            public string PatchedFileSha256;
            public string OriginalHeaderSha256;
            public string HeaderSha256;
        }

        private sealed class Manifest
        {
            public string SourceVersion;
            public string PatchedFile;
            public string PatchedFileSha256;
            public string HeaderSha256;
            public string PatchedExeSha256;
        }

        private sealed class Verification
        {
            public Verification(bool ok, string message)
            {
                Ok = ok;
                Message = message;
            }

            public bool Ok;
            public string Message;
        }
    }
}
