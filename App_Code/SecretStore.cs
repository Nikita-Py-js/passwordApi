using System;
using System.Configuration;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web;
using System.Web.Script.Serialization;

public static class SecretStore
{
    private static string SecretsDir
    {
        get
        {
            string dir = HttpContext.Current.Server.MapPath("~/App_Data/secrets");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static byte[] Key
    {
        get
        {
            string b64 = ConfigurationManager.AppSettings["EncryptionKey"];
            if (string.IsNullOrEmpty(b64))
                throw new InvalidOperationException("EncryptionKey не задан в Web.config");
            byte[] key = Convert.FromBase64String(b64);
            if (key.Length != 32)
                throw new InvalidOperationException("EncryptionKey должен быть 32 байта в base64.");
            return key;
        }
    }

    public static int MaxViewsFromConfig
    {
        get
        {
            int v;
            if (int.TryParse(ConfigurationManager.AppSettings["MaxViews"], out v) && v >= 1)
                return v;
            return 1;
        }
    }

    public static string Create(string plaintext, TimeSpan ttl, int? maxViews = null)
    {
        int mv = maxViews ?? MaxViewsFromConfig;
        if (mv < 1) mv = 1;

        string id = Guid.NewGuid().ToString("N");
        var payload = new SecretPayload
        {
            ExpiresUnix = ToUnix(DateTime.UtcNow.Add(ttl)),
            Data = Encrypt(plaintext),
            ViewCount = 0,
            MaxViews = mv
        };
        string json = new JavaScriptSerializer().Serialize(payload);

        string path = Path.Combine(SecretsDir, id + ".secret");
        string tmp = path + ".tmp";
        // UTF8Encoding(false) не пишет BOM
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, path);
        return id;
    }

    public static TakeResult Take(string id)
    {
        if (!IsValidId(id)) { return null; }

        string path = Path.Combine(SecretsDir, id + ".secret");

        FileStream fs = OpenWithRetry(path);
        if (fs == null) { return null; }

        bool deleteAfter = false;
        try
        {
            string json = ReadAll(fs);
            var payload = new JavaScriptSerializer().Deserialize<SecretPayload>(json);
            if (payload == null) { return null; }

            long now = ToUnix(DateTime.UtcNow);
            if (payload.ExpiresUnix <= now) { deleteAfter = true; return null; }

            int maxViews = payload.MaxViews > 0 ? payload.MaxViews : 1;
            if (payload.ViewCount >= maxViews) { deleteAfter = true; return null; }

            string plaintext = Decrypt(payload.Data);
            payload.ViewCount++;
            payload.MaxViews = maxViews;
            int remaining = maxViews - payload.ViewCount;
            deleteAfter = remaining == 0;

            WriteAll(fs, new JavaScriptSerializer().Serialize(payload));

            var result = new TakeResult
            {
                Secret = plaintext,
                RemainingViews = remaining,
                MaxViews = maxViews,
                ExpiresUnix = payload.ExpiresUnix
            };
            return result;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            fs.Dispose();
            if (deleteAfter)
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
        }
    }

    private static FileStream OpenWithRetry(string path)
    {
        for (int i = 0; i < 40; i++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { Thread.Sleep(25); }
        }
        return null;
    }

    private static string ReadAll(FileStream fs)
    {
        // StreamReader автоматически определяет и удаляет BOM.
        // leaveOpen: true — чтобы не закрыть переданный FileStream до записи.
        fs.Position = 0;
        using (var reader = new StreamReader(fs, Encoding.UTF8, true, 1024, true))
        {
            return reader.ReadToEnd();
        }
    }

    private static void WriteAll(FileStream fs, string text)
    {
        // Encoding.UTF8.GetBytes не добавляет BOM.
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        fs.Position = 0;
        fs.SetLength(0);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush();
    }

    public static void CleanupExpired()
    {
        long now = ToUnix(DateTime.UtcNow);
        foreach (string f in Directory.GetFiles(SecretsDir, "*.secret"))
        {
            try
            {
                // Используем File.ReadAllText для автоматического удаления BOM
                string json = File.ReadAllText(f, Encoding.UTF8);
                var p = new JavaScriptSerializer().Deserialize<SecretPayload>(json);
                if (p == null || p.ExpiresUnix <= now)
                {
                    File.Delete(f);
                    continue;
                }
                int mv = p.MaxViews > 0 ? p.MaxViews : 1;
                if (p.ViewCount >= mv) File.Delete(f);
            }
            catch (IOException) { /* Файл занят или удалён другим запросом. */ }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { /* Не удалять данные при ошибке чтения. */ }
            catch (InvalidOperationException) { }
        }
        foreach (string f in Directory.GetFiles(SecretsDir, "*.claimed_*"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))
                    File.Delete(f);
            }
            catch { /* ignore */ }
        }
    }

    private static bool IsValidId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length != 32) return false;
        for (int i = 0; i < id.Length; i++)
            if (!Uri.IsHexDigit(id[i])) return false;
        return true;
    }

    private static long ToUnix(DateTime utc)
    {
        return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
    }

    private static string Encrypt(string plain)
    {
        using (var aes = Aes.Create())
        {
            aes.Key = Key;
            aes.GenerateIV();
            byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
            using (var enc = aes.CreateEncryptor())
            {
                byte[] cipher = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
                byte[] result = new byte[aes.IV.Length + cipher.Length];
                Buffer.BlockCopy(aes.IV, 0, result, 0, aes.IV.Length);
                Buffer.BlockCopy(cipher, 0, result, aes.IV.Length, cipher.Length);
                return Convert.ToBase64String(result);
            }
        }
    }

    private static string Decrypt(string b64)
    {
        byte[] data = Convert.FromBase64String(b64);
        using (var aes = Aes.Create())
        {
            aes.Key = Key;
            byte[] iv = new byte[16];
            Buffer.BlockCopy(data, 0, iv, 0, 16);
            aes.IV = iv;
            using (var dec = aes.CreateDecryptor())
            {
                byte[] plain = dec.TransformFinalBlock(data, 16, data.Length - 16);
                return Encoding.UTF8.GetString(plain);
            }
        }
    }

    public class SecretPayload
    {
        public long ExpiresUnix { get; set; }
        public string Data { get; set; }
        public int ViewCount { get; set; }
        public int MaxViews { get; set; }
    }

    public class TakeResult
    {
        public string Secret;
        public int RemainingViews;
        public int MaxViews;
        public long ExpiresUnix;
    }
}
