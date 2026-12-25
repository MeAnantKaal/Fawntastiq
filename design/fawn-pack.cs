// Compresses the frames fawn-export.py wrote to obj/fawn into Vendor/Fawn.
// Each file is one Brotli stream, so a frame can borrow from the ones before it.
//     dotnet run design/fawn-pack.cs
using System.IO.Compression;

Directory.CreateDirectory("Vendor/Fawn");
long total = 0;
foreach (var path in Directory.GetFiles("obj/fawn", "*.fawn"))
{
    var target = Path.Combine("Vendor/Fawn", Path.GetFileName(path));
    using (var input = File.OpenRead(path))
    using (var output = File.Create(target))
    using (var packed = new BrotliStream(output, CompressionLevel.SmallestSize))
        input.CopyTo(packed);
    total += new FileInfo(target).Length;
    Console.WriteLine($"{Path.GetFileName(path)}  {new FileInfo(target).Length / 1024} KB");
}
Console.WriteLine($"Total {total / 1048576.0:0.0} MB");
