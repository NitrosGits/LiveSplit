// The parts of LiveSplit.Core's SettingsHelper that run loading and saving need.
using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Xml;

namespace LiveSplit.UI;

public static class SettingsHelper
{
    private static readonly byte[] ImageHeader = ReadImageHeader();

    public static XmlElement ToElement<T>(XmlDocument document, string name, T value)
    {
        XmlElement element = document.CreateElement(name);
        element.InnerText = value?.ToString();
        return element;
    }

    public static XmlAttribute ToAttribute<T>(XmlDocument document, string name, T value)
    {
        XmlAttribute attribute = document.CreateAttribute(name);
        attribute.Value = value?.ToString();
        return attribute;
    }

    public static void CreateSetting<T>(XmlDocument document, XmlElement parent, string name, T value)
    {
        parent.AppendChild(ToElement(document, name, value));
    }

    /// <summary>
    /// Writes an icon the way Windows LiveSplit's splits files store it: a serialized
    /// Bitmap wrapping the encoded image. This mirrors livesplit-core's LSS saver.
    /// </summary>
    public static void CreateSetting(XmlDocument document, XmlElement parent, string name, Image image)
    {
        XmlElement element = document.CreateElement(name);
        if (image is { Data.Length: > 0 })
        {
            byte[] data = image.Data;
            byte[] buffer = new byte[ImageHeader.Length + 4 + 1 + data.Length + 1];
            ImageHeader.CopyTo(buffer, 0);
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(ImageHeader.Length), data.Length);
            buffer[ImageHeader.Length + 4] = 0x2;
            data.CopyTo(buffer, ImageHeader.Length + 5);
            buffer[^1] = 0xB;
            element.AppendChild(document.CreateCDataSection(Convert.ToBase64String(buffer)));
        }

        parent.AppendChild(element);
    }

    private static byte[] ReadImageHeader()
    {
        using Stream stream = typeof(SettingsHelper).Assembly.GetManifestResourceStream("lss_image_header.bin");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
