using System;
using System.IO;
using System.Text;

namespace CustomRemoteKey.Model
{
    public sealed record SaveResult(bool Success, string Error = null);

    /// <summary>置換できるまで既存ファイルに触れず、成功時に前回分を .bak に残す。</summary>
    public static class AtomicConfigFile
    {
        public static SaveResult Write(string path, string json)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
                return new SaveResult(true);
            }
            catch (Exception ex)
            {
                return new SaveResult(false, ex.Message);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception) { /* 後片付けの失敗で本来の保存結果を隠さない。 */ }
            }
        }
    }
}
