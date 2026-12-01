using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using Bonsai;
using OpenCV.Net;

// The Zapit camera's frames brightened for the eye, the task's Camera-Zapit.Data: what StreamDevices streams (View) and
// Zapit's setup saves (Still). lib-open-rigs' camera hands them on raw (Camera-Zapit.Frames); coen-dome-decision-making has the
// same class, until the method is settled and moves into a lab package.
public class ZapitShownFrame
{
    public IplImage View;
    public IplImage Still;
}

[Combinator]
[WorkflowElementCategory(ElementCategory.Combinator)]
[Description("The Zapit camera's raw Frame, View and Still (Camera-Zapit.Frames) brightened for the eye: white is the whole frame averaged over 8 x 8 pixels at WhitePercentile, at least MinWhiteCounts, times the latest white margin (Camera-Zapit.ViewWhiteMargin); a 16-bit View and Still go to 8 bits with that white at 255, saturating. An 8-bit image (Mono8, or a grid run's still at counts / 16) passes as it is.")]
public class ZapitViewWhite
{
    double whitePercentile = 97.3;
    double minWhiteCounts = 16;

    [Description("The percentile of the whole frame, averaged over 8 x 8 pixels, put at white before the margin (rig.yml zapit.camera.viewWhitePercentile).")]
    public double WhitePercentile { get { return whitePercentile; } set { whitePercentile = value; } }

    [Description("The least white, in Mono12 counts, so a dark frame is not stretched up to noise (rig.yml zapit.camera.viewMinWhiteCounts).")]
    public double MinWhiteCounts { get { return minWhiteCounts; } set { minWhiteCounts = value; } }

    // Each frame (Frame, View, Still) brightened with the latest margin; frames before the first margin take 1.
    public IObservable<ZapitShownFrame> Process(IObservable<Tuple<IplImage, IplImage, IplImage>> frames, IObservable<double> margins)
    {
        return Observable.Create<ZapitShownFrame>(observer =>
        {
            var margin = 1.0;
            var gate = new object();
            var marginSubscription = margins.Subscribe(m => { if (m > 0 && !double.IsInfinity(m)) lock (gate) margin = m; }, observer.OnError);
            var frameSubscription = frames.Select(frame =>
            {
                double m;
                lock (gate) m = margin;
                return Shown(frame.Item1, frame.Item2, frame.Item3, WhitePercentile, MinWhiteCounts, m);
            }).Subscribe(observer);
            return new CompositeDisposable(marginSubscription, frameSubscription);
        });
    }

    // The view and still brightened with one white, from the whole frame.
    public static ZapitShownFrame Shown(IplImage frame, IplImage view, IplImage still, double percentile, double minWhiteCounts, double margin)
    {
        var white = frame != null && frame.Depth == IplDepth.U16 ? White(frame, percentile, minWhiteCounts) * margin : 0;
        return new ZapitShownFrame { View = ToEightBit(view, white), Still = ToEightBit(still, white) };
    }

    // The whole frame averaged over 8 x 8 pixels (OpenCV's area resize) at the percentile, at least minWhiteCounts.
    public static double White(IplImage frame, double percentile, double minWhiteCounts)
    {
        if (frame.Depth != IplDepth.U16 || frame.Channels != 1) return minWhiteCounts;
        using (var small = new IplImage(new Size(Math.Max(1, frame.Width / 8), Math.Max(1, frame.Height / 8)), IplDepth.U16, 1))
        {
            CV.Resize(frame, small, SubPixelInterpolation.Area);
            var raw = new short[small.Width * small.Height];
            for (int y = 0; y < small.Height; y++)   // a row at a time: the indexer per pixel is too slow at 30 frames/s
                Marshal.Copy(small.ImageData + y * small.WidthStep, raw, y * small.Width, small.Width);
            var values = Array.ConvertAll(raw, v => (ushort)v);
            Array.Sort(values);
            return Math.Max(minWhiteCounts, values[(int)Math.Round((values.Length - 1) * percentile / 100.0)]);
        }
    }

    // A 16-bit image to 8 bits with white at 255 (rounded, saturating); an 8-bit one, or null, as it is.
    public static IplImage ToEightBit(IplImage image, double white)
    {
        if (image == null || image.Depth != IplDepth.U16 || !(white > 0)) return image;
        var eight = new IplImage(image.Size, IplDepth.U8, 1);
        CV.ConvertScale(image, eight, 255.0 / white, 0);
        return eight;
    }
}
