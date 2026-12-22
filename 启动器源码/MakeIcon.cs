using System;
using System.IO;
using System.Windows.Media.Imaging;
class MakeIcon
{
    [STAThread] public static void Main(string[] args)
    {
        using(var stream=new MemoryStream())
        using(var writer=new BinaryWriter(File.Create(args[0]))){
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(Artwork.Logo(128)));png.Save(stream);
            writer.Write(new byte[]{0,0,1,0,1,0,128,128,0,0,1,0,32,0});
            writer.Write((int)stream.Length);writer.Write(22);writer.Write(stream.ToArray());
        }
    }
}
