#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal sealed class LssCredentialStore : IDisposable
{
    private readonly FileStream _lease;
    private readonly string _path;

    private LssCredentialStore(string path, FileStream lease)
    {
        _path = path;
        _lease = lease;
    }

    internal static LssCredentialStore Open(string storageKey)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Dicebound", "Lss");
        using var sha = SHA256.Create();
        string key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(storageKey))).Replace("-", "");
        string path = Path.Combine(directory, key);
        try
        {
            Directory.CreateDirectory(directory);
            return new LssCredentialStore(path + ".dat",
                new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            throw new LssException("Хранилище доступа LSS занято или недоступно. Проверьте другие окна Dicebound.");
        }
    }

    internal JObject Load() => Read(_path);
    internal JObject LoadRolls() => Read(_path + ".rolls");
    internal JObject LoadPending() => Read(_path + ".command");

    private static JObject Read(string path)
    {
        if (!File.Exists(path)) return null;
        byte[] clear = Transform(File.ReadAllBytes(path), protect: false);
        try
        {
            using var input = new MemoryStream(clear);
            using var reader = new JsonTextReader(new StreamReader(input, Encoding.UTF8))
            {
                DateParseHandling = DateParseHandling.None
            };
            return JObject.Load(reader);
        }
        finally { Array.Clear(clear, 0, clear.Length); }
    }

    internal void Save(JObject value) => Write(_path, value);
    internal void SaveRolls(JObject value) => Write(_path + ".rolls", value);
    internal void SavePending(JObject value) => Write(_path + ".command", value);
    internal void ClearPending() => File.Delete(_path + ".command");

    private static void Write(string path, JObject value)
    {
        byte[] clear = Encoding.UTF8.GetBytes(value.ToString(Formatting.None));
        byte[] encrypted;
        try { encrypted = Transform(clear, protect: true); }
        finally { Array.Clear(clear, 0, clear.Length); }
        string temporary = path + ".tmp";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(encrypted, 0, encrypted.Length);
            file.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    internal void Forget()
    {
        File.Delete(_path + ".tmp");
        File.Delete(_path);
    }

    public void Dispose() => _lease.Dispose();

    internal static byte[] Transform(byte[] data, bool protect)
    {
        const int UiForbidden = 1;
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var input = new DataBlob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
        DataBlob output = default;
        try
        {
            bool success = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!success) throw new LssException("Windows не смогла прочитать или сохранить доступ LSS.");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                if (!protect)
                    for (int i = 0; i < output.Size; i++) Marshal.WriteByte(output.Data, i, 0);
                LocalFree(output.Data);
            }
            handle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        internal int Size;
        internal IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob input, string description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
#endif
