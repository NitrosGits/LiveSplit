// Stand-ins for the Windows-only types that the shared LiveSplit.Core sources mention.
using System;
using System.IO;
using System.Xml;

namespace System.Drawing
{
    /// <summary>
    /// An icon kept as its encoded bytes, exactly as stored in the splits file.
    /// </summary>
    public sealed class Image : IDisposable, ICloneable
    {
        public byte[] Data { get; }

        private Image(byte[] data) { Data = data; }

        public static Image FromStream(Stream stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return new Image(copy.ToArray());
        }

        public object Clone() => new Image(Data);

        public void Dispose() { }
    }
}

namespace System.Windows.Forms
{
    public class Form { }
}

namespace LiveSplit.UI
{
    public interface ILayout : ICloneable { }
}

namespace LiveSplit.Options
{
    /// <summary>
    /// The split colors, with the values of the Windows version's default layout.
    /// </summary>
    public class LayoutSettings : ICloneable
    {
        public System.Drawing.Color TextColor { get; set; } = System.Drawing.Color.FromArgb(255, 255, 255);
        public System.Drawing.Color AheadGainingTimeColor { get; set; } = System.Drawing.Color.FromArgb(41, 204, 84);
        public System.Drawing.Color AheadLosingTimeColor { get; set; } = System.Drawing.Color.FromArgb(112, 204, 137);
        public System.Drawing.Color BehindGainingTimeColor { get; set; } = System.Drawing.Color.FromArgb(204, 120, 112);
        public System.Drawing.Color BehindLosingTimeColor { get; set; } = System.Drawing.Color.FromArgb(204, 55, 41);
        public System.Drawing.Color BestSegmentColor { get; set; } = System.Drawing.Color.FromArgb(216, 175, 31);
        public bool ShowBestSegments { get; set; } = true;
        public bool UseRainbowColor { get; set; }

        public object Clone() => MemberwiseClone();
    }

    public interface ISettings : ICloneable
    {
        bool SimpleSumOfBest { get; }
        int HcpHistorySize { get; }
        int HcpNBestRuns { get; }
        double SegmentPercentile { get; }
    }

    public class PortableSettings : ISettings
    {
        public bool SimpleSumOfBest { get; set; }
        public int HcpHistorySize { get; set; } = 20;
        public int HcpNBestRuns { get; set; } = 8;
        public double SegmentPercentile { get; set; } = Model.Comparisons.SegmentPercentileComparisonGenerator.DefaultPercentile;
        public object Clone() => MemberwiseClone();
    }
}

namespace LiveSplit.Model.Input
{
    public delegate void EventHandlerT<T>(object sender, T value);
}

namespace LiveSplit.Model
{
    public interface IAutoSplitterComponent
    {
        XmlNode GetSettings(XmlDocument document);
    }

    /// <summary>
    /// Auto splitters are not supported yet, so a run never has one.
    /// </summary>
    public class AutoSplitter : ICloneable
    {
        public bool IsActivated => false;
        public IAutoSplitterComponent Component => null;
        public AutoSplitter Clone() => this;
        object ICloneable.Clone() => this;
    }
}
