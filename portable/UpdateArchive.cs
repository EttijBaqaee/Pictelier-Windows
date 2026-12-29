using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pictelier.Update
{
    // The publisher emits classic UTF-8 ZIPs of regular files, no directory entries.
    // Extraction is into a private, previously unused staging directory, never live files.
    internal static class UpdateArchive
    {
        private const string Prefix = "Pictelier/";
        private const string Stamp = "core/portable/windows-version.txt";
        private const int MaxEntries = 20000;
        private const long MiB = 1024L * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Reserved = new Regex(@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|CLOCK\$|(?:COM|LPT)[0-9¹²³])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Tag = new Regex(@"\Av((?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){3})-win\.([1-9][0-9]{0,9})\z", RegexOptions.CultureInvariant);
        private static readonly string[] Roots = { "Pictelier.exe", "Settings.exe", "LICENSE", "NOTICE", "使用说明.txt" };
        private static readonly string[] Required = {
            Stamp, "core/portable/Updater.exe", "core/portable/Device.exe", "core/portable/manager.mjs", "core/portable/config.mjs", "core/portable/recovery.mjs",
            "core/desktop/Pictelier.exe", "core/desktop/Pictelier.dll", "core/desktop/App.xbf", "core/desktop/Pictelier.pri",
            "core/desktop/App.ico", "core/desktop/Icon.png", "core/desktop/coreclr.dll", "core/desktop/Microsoft.UI.Xaml.dll",
            "core/node.exe", "core/ffmpeg.exe", "core/dist/index.html", "core/server/dist/index.js",
            "licenses/Node/LICENSE.txt", "licenses/ffmpeg/LICENSE.txt"
        };

        private static void Require(bool condition, string problem)
        {
            if (!condition) throw new InvalidDataException(problem);
        }

        private static Version ParseTag(string value, out int revision)
        {
            Match match = Tag.Match(value ?? "");
            Require(match.Success, "Windows 更新版本号不合法。");
            Version version = new Version(match.Groups[1].Value);
            Require(Int32.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out revision) &&
                    version.Major <= 65535 && version.Minor <= 65535 && version.Build <= 65535 && version.Revision <= 65535,
                    "Windows 更新版本号超出范围。");
            return version;
        }

        // Framework ZipArchiveEntry does not consistently expose ExternalAttributes.
        // Inspect the bounded central directory before allowing ZipArchive to allocate entries.
        private static string[] InspectDirectory(Stream file)
        {
            const string error = "更新包的 ZIP 目录无效或包含不支持的条目。";
            using (BinaryReader reader = new BinaryReader(file, Utf8, true))
            {
                file.Position = file.Length - 22;
                Require(reader.ReadUInt32() == 0x06054b50 && reader.ReadUInt32() == 0, error);
                int count = reader.ReadUInt16();
                Require(count > 0 && count <= MaxEntries && reader.ReadUInt16() == count, error);
                long size = reader.ReadUInt32(), offset = reader.ReadUInt32();
                Require(reader.ReadUInt16() == 0 && size <= 16 * MiB && offset + size == file.Length - 22, error);
                file.Position = offset;
                string[] names = new string[count];
                for (int i = 0; i < count; i++)
                {
                    Require(reader.ReadUInt32() == 0x02014b50, error);
                    file.Position += 4;
                    int flags = reader.ReadUInt16(), method = reader.ReadUInt16();
                    Require((flags & ~0x080e) == 0 && (method == 0 || method == 8), error);
                    file.Position += 16;
                    int nameSize = reader.ReadUInt16(), extra = reader.ReadUInt16(), comment = reader.ReadUInt16();
                    Require(nameSize > 0 && nameSize <= 768 && reader.ReadUInt16() == 0, error);
                    reader.ReadUInt16();
                    uint attributes = reader.ReadUInt32(), kind = (attributes >> 16) & 0xf000U;
                    Require((attributes & 0x410U) == 0 && (kind == 0 || kind == 0x8000U), "更新包不允许目录、链接或特殊文件。");
                    Require(reader.ReadUInt32() < offset, error);
                    names[i] = Utf8.GetString(reader.ReadBytes(nameSize));
                    file.Position += extra + comment;
                    Require(file.Position <= offset + size, error);
                }
                Require(file.Position == offset + size, error);
                return names;
            }
        }

        private static void CheckFolder(string folder)
        {
            FileAttributes attributes = File.GetAttributes(folder);
            Require((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory,
                    "更新暂存目录包含链接或不是正常目录。");
        }

        private static string ValidatePath(string full, string root, HashSet<string> files, Dictionary<string,string> folders)
        {
            const string invalid = "更新包包含非法路径或不允许的文件。";
            const string duplicate = "更新包存在重名文件或文件与目录冲突。";
            Require(full.StartsWith(Prefix, StringComparison.Ordinal), invalid);
            string path = full.Substring(Prefix.Length);
            Require(path.StartsWith("core/", StringComparison.Ordinal) || path.StartsWith("licenses/", StringComparison.Ordinal) ||
                    Array.IndexOf(Roots, path) >= 0, invalid);
            string[] parts = path.Split('/');
            Require(parts.Length <= 32, invalid);
            string prefix = "";
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                Require(part.Length > 0 && part.Length <= 180 && part.Trim() == part && !part.EndsWith(".", StringComparison.Ordinal) &&
                        part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && part.IndexOf('~') < 0 &&
                        !Reserved.IsMatch(part.Split('.')[0].TrimEnd()) && part.IsNormalized(NormalizationForm.FormC), invalid);
                foreach (char c in part)
                    Require(!Char.IsControl(c) && Char.GetUnicodeCategory(c) != UnicodeCategory.Format, invalid);
                if (i == parts.Length - 1) break;
                prefix = prefix.Length == 0 ? part : prefix + "/" + part;
                string prior;
                Require(!files.Contains(prefix) && (!folders.TryGetValue(prefix, out prior) || prior == prefix), duplicate);
                folders[prefix] = prefix;
            }
            Require(!folders.ContainsKey(path) && files.Add(path), duplicate);
            string target = root + path.Replace('/', '\\');
            Require(target.Length < 260 && Path.GetDirectoryName(target).Length < 248, "更新路径过长，请移至较短的本机路径。");
            Require(String.Equals(Path.GetFullPath(target), target, StringComparison.OrdinalIgnoreCase), invalid);
            return path;
        }

        internal static void Extract(string zipFile, string destination, string expectedSha256, string currentTag, string nextTag)
        {
            int oldRev, newRev;
            Version current = ParseTag(currentTag, out oldRev), next = ParseTag(nextTag, out newRev);
            Require(next > current || (next == current && newRev > oldRev), "只允许更新至更高的 Windows 版本。");
            Require(Regex.IsMatch(expectedSha256 ?? "", @"\A[0-9a-fA-F]{64}\z"), "更新包 SHA-256 格式不正确。");
            DirectoryInfo dest = new DirectoryInfo(Path.GetFullPath(destination));
            Require(dest.Parent != null && !dest.FullName.StartsWith(@"\\", StringComparison.Ordinal), "请使用本机更新暂存目录。");
            for (DirectoryInfo p = dest; p != null; p = p.Parent) CheckFolder(p.FullName);
            foreach (string item in Directory.EnumerateFileSystemEntries(dest.FullName)) throw new InvalidDataException("更新暂存目录不是空目录。");
            string root = dest.FullName.TrimEnd('\\') + "\\";
            Require((File.GetAttributes(zipFile) & FileAttributes.ReparsePoint) == 0, "不允许使用链接作为更新包。");
            using (FileStream stream = new FileStream(zipFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Require(stream.Length >= 22 && stream.Length <= 1024 * MiB, "更新包大小超出范围。");
                using (SHA256 sha = SHA256.Create())
                    Require(String.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), expectedSha256, StringComparison.OrdinalIgnoreCase), "更新包 SHA-256 校验失败。");
                string[] names = InspectDirectory(stream);
                stream.Position = 0;
                using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Read, true, Utf8))
                {
                    Require(zip.Entries.Count == names.Length, "更新包目录条目数不一致。");
                    HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Dictionary<string,string> folders = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    Dictionary<string,ZipArchiveEntry> items = new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                    long total = 0;
                    for (int i = 0; i < names.Length; i++)
                    {
                        ZipArchiveEntry e = zip.Entries[i];
                        Require(names[i] == e.FullName, "更新包文件名编码不正确。");
                        string path = ValidatePath(e.FullName, root, files, folders);
                        Require(e.Length >= 0 && e.Length <= 512 * MiB && e.CompressedLength <= stream.Length && (total += e.Length) <= 2048 * MiB,
                                "更新包展开体积超出范围。");
                        items.Add(path, e);
                    }
                    foreach (string name in Roots) Require(items.ContainsKey(name) && items[name].Length > 0, "更新包缺少根目录文件：" + name);
                    foreach (string name in Required) Require(items.ContainsKey(name) && items[name].Length > 0, "更新包缺少组件：" + name);
                    Require(items[Stamp].Length <= 128, "Windows 版本文件过长。");
                    byte[] buffer = new byte[81920];
                    foreach (KeyValuePair<string,ZipArchiveEntry> item in items)
                    {
                        string target = root + item.Key.Replace('/', '\\');
                        string parent = root;
                        CheckFolder(parent);
                        string[] parts = item.Key.Split('/');
                        for (int i = 0; i < parts.Length - 1; i++)
                        {
                            parent = Path.Combine(parent, parts[i]);
                            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                            CheckFolder(parent);
                        }
                        using (Stream input = item.Value.Open())
                        using (FileStream output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            long left = item.Value.Length;
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                Require(read <= left, "更新包实际展开体积超过声明值。");
                                output.Write(buffer, 0, read);
                                left -= read;
                            }
                            Require(left == 0, "更新包内容不完整。");
                        }
                    }
                }
            }
            string actual = Utf8.GetString(File.ReadAllBytes(root + Stamp.Replace('/', '\\'))).TrimStart('\uFEFF').Trim();
            Require(actual == nextTag, "更新包内的 Windows 版本与目标版本不一致。");
            foreach (string exe in new string[] { "Pictelier.exe", "Settings.exe", @"core\desktop\Pictelier.exe" })
                Require(FileVersionInfo.GetVersionInfo(root + exe).FileVersion == next.ToString(), "更新包内的程序文件版本不匹配。");
        }
    }
}
