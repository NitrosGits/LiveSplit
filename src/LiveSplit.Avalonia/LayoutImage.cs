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

    /// <summary>What plays in the places for videos, which the owner keeps up to date.</summary>
    public LayoutVideos Videos { get; set; }

    private readonly System.Collections.Generic.Dictionary<int, WriteableBitmap> pictures = [];
    private double scaling = 1;

    public void Use(OriginalLayout next)
    {
        Layout?.Dispose();
        Layout = next;
        bitmap?.Dispose();
        bitmap = null;
        foreach (WriteableBitmap picture in pictures.Values)
        {
            picture.Dispose();
        }

        pictures.Clear();
        IsVisible = next != null;
    }

    public void Draw(double scaling)
    {
        var size = new PixelSize((int)Math.Round(Bounds.Width * scaling), (int)Math.Round(Bounds.Height * scaling));
        if (Layout == null || size.Width < 1 || size.Height < 1)
        {
            return;
        }

        this.scaling = scaling;
        bool fresh = bitmap == null || bitmap.PixelSize != size;
        if (Layout.Videos.Count > 0 && (fresh || Layout.SlotsStale))
        {
            Layout.VideoSlots(size.Width, size.Height);
            fresh = true;
        }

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

        UpdateVideos();
        InvalidateVisual();
    }

    private void UpdateVideos()
    {
        if (Videos == null)
        {
            return;
        }

        for (int i = 0; i < Layout.Videos.Count; i++)
        {
            if (Videos.TakeFrame(i) is not { } frame)
            {
                continue;
            }

            (int width, int height) = Videos.FrameSize(i);
            if (frame.Length != width * height * 4)
            {
                continue;
            }

            if (!pictures.TryGetValue(i, out WriteableBitmap picture) || picture.PixelSize != new PixelSize(width, height))
            {
                picture?.Dispose();
                pictures[i] = picture = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }

            using ILockedFramebuffer buffer = picture.Lock();
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(frame, y * width * 4, buffer.Address + (y * buffer.RowBytes), width * 4);
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        // Black behind it, as parts of a layout may be see-through.
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (bitmap != null)
        {
            context.DrawImage(bitmap, new Rect(Bounds.Size));
        }

        if (Layout != null && Videos != null)
        {
            for (int i = 0; i < Layout.Videos.Count; i++)
            {
                (int x, int y, int width, int height) = Layout.Videos[i].Slot;
                if (Videos.IsShown(i) && pictures.TryGetValue(i, out WriteableBitmap picture))
                {
                    context.DrawImage(picture, new Rect(x / scaling, y / scaling, width / scaling, height / scaling));
                }
            }
        }
    }
}
