using System.Security.Cryptography;
using System.Reflection;

static class Components
{
    static Stream Resource(string file)
    {
        var asm = Assembly.GetExecutingAssembly();
        if (asm.GetManifestResourceStream(file + ".br") is Stream br) return new System.IO.Compression.BrotliStream(br, System.IO.Compression.CompressionMode.Decompress);
        return asm.GetManifestResourceStream(file) ?? throw new FileNotFoundException(file);
    }
    public static string Extract(string file, string expected)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskPair", "runtime", expected[..16]);
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, file);
        bool Verified(string name)
        {
            using var src = File.OpenRead(name);
            return Convert.ToHexString(SHA256.HashData(src)) == expected;
        }
        if (File.Exists(path) && Verified(path)) return path;
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var src = Resource(file))
            using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) src.CopyTo(dst);
            if (!Verified(temp)) throw new InvalidDataException("Invalid component");
            try { File.Move(temp, path, true); }
            catch (IOException) when (File.Exists(path) && Verified(path)) { }
        }
        finally { File.Delete(temp); }
        return path;
    }
}
