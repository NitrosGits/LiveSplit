using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LiveSplit.Model;

namespace LiveSplit.Avalonia;

/// <summary>Shows a layout from Windows, drawn at the screen's real resolution.</summary>
internal sealed class LayoutImage : Control
{
    private byte[] pixels;
    private WriteableBitmap bitmap;

    public OriginalLayout Layout { get; private set; }

    public void Use(OriginalLayout next)
    {
        Layout?.Dispose();
        Layout = next;
        bitmap?.Dispose();
        bitmap = null;
        IsVisible = next != null;
    }

    public void Draw(double scaling)
    {
        var size = new PixelSize((int)Math.Round(Bounds.Width * scaling), (int)Math.Round(Bounds.Height * scaling));
        if (Layout == null || size.Width < 1 || size.Height < 1)
        {
            return;
        }

        bool fresh = bitmap == null || bitmap.PixelSize != size;
        if (fresh)
        {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
            pixels = GC.AllocateArray<byte>(size.Width * size.Height * 4, pinned: true);
        }

        Layout.Render(Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), size.Width, size.Height, fresh);
        using (ILockedFramebuffer frame = bitmap.Lock())
        {
            for (int y = 0; y < size.Height; y++)
            {
                Marshal.Copy(pixels, y * size.Width * 4, frame.Address + (y * frame.RowBytes), size.Width * 4);
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // Black behind it, as parts of a layout may be see-through.
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (bitmap != null)
        {
            context.DrawImage(bitmap, new Rect(Bounds.Size));
        }
    }
}
