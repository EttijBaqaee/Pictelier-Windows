using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Pictelier.Update
{
    internal static class ArchiveTests
    {
        private const string Current = "v0.3.66.28-win.1";
        private const string Next = "v0.3.66.28-win.2";

        internal static void Run(string scratch, string program)
        {
            string home = Directory.CreateDirectory(Path.Combine(scratch, "archive-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
            Reject(home, "SHA-256", Current, Next, true, false, "Pictelier/core/one");
            Reject(home, "更高", Current, Current, false, false, "Pictelier/core/one");
            Reject(home, "更高", Current, "v0.3.66.27-win.99", false, false, "Pictelier/core/one");
            Reject(home, "不合法", Current, "v0.3.66.28-win.02", false, false, "Pictelier/core/one");
            Reject(home, "不合法", Current, Next + "\n", false, false, "Pictelier/core/one");
            Reject(home, "不合法", "v0.3.66.28", Next, false, false, "Pictelier/core/one");
            foreach (string name in new string[]{"core/../../outside", "core/../data/app.db", "data/app.db", "config/portable.json", "logs/service.log",
                    "core//test", "core/test.", "core/../foo", "core/aux.txt", "core/test:stream", @"core/sub\..\bad", "core/PROGRA~1/one", "core/C:/test"})
                Reject(home, "非法路径", Current, Next, false, false, "Pictelier/" + name);
            Reject(home, "非法路径", Current, Next, false, false, "Other/core/file");
            Reject(home, "重名", Current, Next, false, false, "Pictelier/core/one", "Pictelier/core/ONE");
            Reject(home, "重名", Current, Next, false, false, "Pictelier/core/one/test", "Pictelier/core/one");
            Reject(home, "特殊文件", Current, Next, false, true, "Pictelier/core/link");
            Reject(home, "缺少", Current, "v0.3.66.28-win.10", false, false, "Pictelier/core/one");
            if (File.Exists(Path.Combine(home,"outside"))) throw new Exception("ZIP escaped staging");
            Console.WriteLine("PASS Windows archive guards: hash, versions, paths, aliases, links, collisions and missing files");
        }

        private static void Reject(string home, string reason, string current, string next, bool corrupt, bool link, params string[] names)
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string dir = Directory.CreateDirectory(Path.Combine(home, id)).FullName, file = dir + ".zip";
            using (FileStream data = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
            using (ZipArchive zip = new ZipArchive(data, ZipArchiveMode.Create, false, Encoding.UTF8))
                foreach (string name in names) using (Stream entry = zip.CreateEntry(name).Open()) entry.WriteByte(1);
            if (link)
            {
                byte[] data = File.ReadAllBytes(file);
                int central = BitConverter.ToInt32(data, data.Length - 6);
                data[central+5] = 3; data[central+41] = 0xa1;
                File.WriteAllBytes(file, data);
            }
            string hash;
            using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-", "");
            try { UpdateArchive.Extract(file, dir, corrupt ? new string('0',64) : hash, current, next); }
            catch (InvalidDataException ex)
            {
                if (!ex.Message.Contains(reason)) throw new Exception("Expected rejection: " + reason + " / " + names[0], ex);
                if (Directory.GetFileSystemEntries(dir).Length != 0) throw new Exception("Rejected ZIP wrote a staging file");
                return;
            }
            throw new Exception("Expected ZIP rejection: " + reason);
        }
    }
}
