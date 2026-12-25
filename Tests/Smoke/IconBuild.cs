using System.Drawing.Imaging;
static class IconBuild
{
    public static void Write()
    {
        int[] sizes=[16,20,24,32,40,48,64,96,128,256];
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
        int offset=6+16*sizes.Length;
        foreach(int n in sizes)
        {
            using var bmp=new Bitmap(n,n);
            using(var g=Graphics.FromImage(bmp)) Fawn.Draw(g,0,0,n); 
            using var png=new MemoryStream(); bmp.Save(png,ImageFormat.Png);
            writer.Write((byte)n); writer.Write((byte)n); writer.Write((short)0);
            writer.Write((short)1); writer.Write((short)32); writer.Write((int)png.Length); writer.Write(offset);
            var pos=buffer.Position; buffer.Position=offset; png.WriteTo(buffer); buffer.Position=pos;
            offset+=(int)png.Length;
        }
        File.WriteAllBytes("Fawntastiq.ico",buffer.ToArray());
    }
}

