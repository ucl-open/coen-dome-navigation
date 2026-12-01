using System;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Bonsai;
using OpenCV.Net;

// The Zapit camera's frames on the recording's scale, the task's Camera-Zapit.Data: what StreamDevices streams (View) and
// Zapit's setup saves (Still). lib-open-rigs' camera hands them on raw (Camera-Zapit.Frames) and records its mp4 with
// rig.yml zapit.camera.recordingWhiteCounts as 255; coen-dome-decision-making has the same class, until it moves into a lab package.
public class ZapitShownFrame
{
    public IplImage View;
    public IplImage Still;
}

[Combinator]
[WorkflowElementCategory(ElementCategory.Combinator)]
[Description("The Zapit camera's raw View and Still (Camera-Zapit.Frames) on the recording's scale, the same for every frame: a 16-bit Still goes to 8 bits with RecordingWhiteCounts at 255 (rounded, saturating), pixel for pixel what the mp4 records, never the margin; a 16-bit View with RecordingWhiteCounts times the latest white margin (Camera-Zapit.ViewWhiteMargin) at 255, so at margin 1 it is the recording cut to the crop. An 8-bit image (Mono8, or a grid run's still at counts / 16) passes as it is.")]
public class ZapitViewWhite
{
    double recordingWhiteCounts = 4095;

    [Description("The Mono12 count the recording shows as 255 (rig.yml zapit.camera.recordingWhiteCounts); 4095 is the camera's whole range.")]
    public double RecordingWhiteCounts { get { return recordingWhiteCounts; } set { recordingWhiteCounts = value; } }

    // Each frame (View, Still) on the scale, the view with the latest margin (1 before the first).
    public IObservable<ZapitShownFrame> Process(IObservable<Tuple<IplImage, IplImage>> frames, IObservable<double> margins)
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
                return Shown(frame.Item1, frame.Item2, RecordingWhiteCounts, m);
            }).Subscribe(observer);
            return new CompositeDisposable(marginSubscription, frameSubscription);
        });
    }

    // The view with white = recordingWhiteCounts x margin at 255; the still on the recording's scale, never the margin.
    public static ZapitShownFrame Shown(IplImage view, IplImage still, double recordingWhiteCounts, double margin)
    {
        if (!(recordingWhiteCounts > 0))
            throw new ArgumentOutOfRangeException("recordingWhiteCounts", recordingWhiteCounts, "The recording's white must be above 0 counts (rig.yml zapit.camera.recordingWhiteCounts).");
        return new ZapitShownFrame { View = ToEightBit(view, recordingWhiteCounts * margin), Still = ToEightBit(still, recordingWhiteCounts) };
    }

    // A 16-bit image to 8 bits with white at 255 (rounded, saturating), as lib-open-rigs' ZapitFrameDepth.ToEightBit
    // records it; an 8-bit one, or null, as it is.
    public static IplImage ToEightBit(IplImage image, double white)
    {
        if (image == null || image.Depth != IplDepth.U16) return image;
        var eight = new IplImage(image.Size, IplDepth.U8, 1);
        CV.ConvertScale(image, eight, 255.0 / white, 0);
        return eight;
    }
}
