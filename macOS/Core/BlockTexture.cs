// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PCLLF.Mac.Rendering;

// ImageIO decodes only bounded PNGs. Copy the first square frame of animated
// sprites to 16×16 pixels, independent of source resolution and ZIP lifetime.
internal static class BlockTexture {
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string IO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Rect(double X,double Y,double Width,double Height);
    [DllImport(CF)] private static extern nint CFDataCreate(nint allocator,byte[] bytes,nint count);
    [DllImport(CF)] private static extern void CFRelease(nint value);
    [DllImport(IO)] private static extern nint CGImageSourceCreateWithData(nint data,nint options);
    [DllImport(IO)] private static extern nint CGImageSourceCreateImageAtIndex(nint source,nuint index,nint options);
    [DllImport(IO)] private static extern int CGImageSourceGetStatusAtIndex(nint source,nuint index);
    [DllImport(CG)] private static extern nint CGImageCreateWithImageInRect(nint image,Rect bounds);
    [DllImport(CG)] private static extern nint CGColorSpaceCreateDeviceRGB();
    [DllImport(CG)] private static extern void CGColorSpaceRelease(nint value);
    [DllImport(CG)] private static extern nint CGBitmapContextCreate(nint data,nuint width,nuint height,nuint bits,nuint stride,nint space,uint flags);
    [DllImport(CG)] private static extern void CGContextSetInterpolationQuality(nint context,int quality);
    [DllImport(CG)] private static extern void CGContextDrawImage(nint context,Rect bounds,nint image);
    [DllImport(CG)] private static extern void CGContextRelease(nint context);
    [DllImport(CG)] private static extern void CGImageRelease(nint image);

    internal static byte[]? Read(byte[]? png) {
        if (png is not {Length:>=33 and <=2097152} || !png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
            !png.AsSpan(12,4).SequenceEqual("IHDR"u8)) return null;
        int w=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)),h=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (w is <=0 or >2048 || h is <=0 or >8192 || w*h>4194304) return null;
        nint data=0,source=0,image=0,sprite=0,rgb=0,context=0;
        var pixels=new byte[16*16*4];
        var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
        try {
            data=CFDataCreate(0,png,png.Length);
            if (data==0 || (source=CGImageSourceCreateWithData(data,0))==0 ||
                (image=CGImageSourceCreateImageAtIndex(source,0,0))==0 || CGImageSourceGetStatusAtIndex(source,0)!=0) return null;
            if (h>w && h%w==0) sprite=CGImageCreateWithImageInRect(image,new Rect(0,0,w,w));
            rgb=CGColorSpaceCreateDeviceRGB();
            if (rgb==0) return null;
            context=CGBitmapContextCreate(pin.AddrOfPinnedObject(),16,16,8,64,rgb,0x2002);
            if (context==0) return null;
            CGContextSetInterpolationQuality(context,1);
            CGContextDrawImage(context,new Rect(0,0,16,16),sprite!=0 ? sprite:image);
            // The Metal pipeline uses straight alpha for both transparent
            // cutouts and water. ImageIO's context returns premultiplied BGRA.
            for (int i=0;i<pixels.Length;i+=4) {
                int alpha=pixels[i+3];
                if (alpha is 0 or 255) continue;
                for (int k=i;k<i+3;k++) pixels[k]=(byte)Math.Min(255,(pixels[k]*255+alpha/2)/alpha);
            }
            return pixels;
        } finally {
            if (context!=0) CGContextRelease(context);
            if (rgb!=0) CGColorSpaceRelease(rgb);
            if (sprite!=0) CGImageRelease(sprite);
            if (image!=0) CGImageRelease(image);
            if (source!=0) CFRelease(source);
            if (data!=0) CFRelease(data);
            pin.Free();
        }
    }
}
