using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Services.Character3D;

// The protected region is copied from the original in straight-alpha BGRA8, including RGB under zero alpha.
internal static class FrameRetouch
{
    internal static (byte[] Bytes, int Width, int Height) Read(string file)
    {
        using var stream = File.OpenRead(file);
        BitmapSource bitmap = BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
        int width=bitmap.PixelWidth, height=bitmap.PixelHeight;
        if ((long)width*height > IdeogramSizes.MaximumPixels) throw new InvalidDataException("frame");
        if (bitmap.Format != PixelFormats.Bgra32)
            bitmap = new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
        var data=new byte[width*height*4];
        bitmap.CopyPixels(data,width*4,0);
        return (data,width,height);
    }

    internal static void Composite(string source,string painting,string maskPath,string destination,
        OutputProvenance provenance,CancellationToken token)
    {
        var (pixels,width,height)=Read(source);
        var mask=Read(maskPath);
        var candidate=Read(painting);
        if (mask.Width!=width || mask.Height!=height) throw new InvalidDataException("mask");
        var any=false;
        for(var y=0;y<height;y++)
        {
            token.ThrowIfCancellationRequested();
            for(var x=0;x<width;x++)
            {
                var i=4*(y*width+x);
                int weight=mask.Bytes[i+3];
                if(weight==0) continue;
                any=true;
                var j=4*((int)((y+.5)*candidate.Height/height)*candidate.Width+(int)((x+.5)*candidate.Width/width));
                for(var ch=0;ch<3;ch++) pixels[i+ch]=(byte)((candidate.Bytes[j+ch]*weight+pixels[i+ch]*(255-weight)+127)/255);
            }
        }
        if(!any)throw new InvalidDataException("mask");
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4)));
        SceneArchive.Atomic(destination,s=>encoder.Save(s));
        PngMetadataWriter.Write(destination,new Dictionary<string,string>{
            ["LOPATA.Provenance"]=provenance.Json(),["XML:com.adobe.xmp"]=provenance.Xmp()
        },token);
        var final=Read(destination);
        if(!pixels.AsSpan().SequenceEqual(final.Bytes))throw new InvalidDataException("protected area");
    }
}
