using System;
using System.Reactive.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCV.Net;
using OpenRigs.Zapit;

namespace Extensions.Tests
{
    // The view and still against what lib-open-rigs' camera records (OpenRigs.Zapit 0.1.1-coen-lab.28, ZapitFrameDepth.Frame,
    // the code ZapitPylonCapture runs on every grab, called by reflection as it is internal).
    [TestClass]
    public class ZapitViewWhiteTests
    {
        static readonly Assembly Zapit = typeof(ZapitFrame).Assembly;
        static readonly Type CropState = Zapit.GetType("OpenRigs.Zapit.ZapitCropState", true);
        static readonly MethodInfo FrameMethod = Zapit.GetType("OpenRigs.Zapit.ZapitFrameDepth", true).GetMethod("Frame", BindingFlags.Public | BindingFlags.Static);

        // The camera's ZapitFrame for a grab, its view and video crops both set to crop (an empty one the whole frame).
        static ZapitFrame Grab(IplImage image, bool grid, Rect crop, double whiteCounts)
        {
            return (ZapitFrame)FrameMethod.Invoke(null, new object[] { image, grid, Crop(crop), Crop(crop), whiteCounts, 1L, 0L });
        }

        static object Crop(Rect crop)
        {
            var state = Activator.CreateInstance(CropState, true);
            CropState.GetMethod("Set").Invoke(state, new object[] { crop, 1 });
            return state;
        }

        static byte[] Bytes(IplImage image)
        {
            Assert.AreEqual(IplDepth.U8, image.Depth);
            var bytes = new byte[image.Width * image.Height];
            for (int y = 0; y < image.Height; y++) Marshal.Copy(image.ImageData + y * image.WidthStep, bytes, y * image.Width, image.Width);
            return bytes;
        }

        // A Mono12 frame (16-bit counts) of the size, from a seeded draw: a dim skull with a few bright head-bar rows and glints.
        static IplImage Frame(int width, int height, int seed, int skull, int bright)
        {
            var random = new Random(seed);
            var frame = new IplImage(new Size(width, height), IplDepth.U16, 1);
            var counts = new short[width];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var value = random.Next(skull + 1);
                    if (y % 17 == 0 || random.Next(200) == 0) value = random.Next(bright + 1);
                    counts[x] = (short)value;
                }
                Marshal.Copy(counts, 0, frame.ImageData + y * frame.WidthStep, width);
            }
            return frame;
        }

        static readonly Rect Whole = new Rect(0, 0, 0, 0);
        class Case
        {
            public int Width, Height, Skull, Bright;
            public double White;
            public Rect Crop;
        }

        static readonly Case[] Cases =
        {
            new Case { Width = 1936, Height = 1216, Skull = 46, Bright = 4095, White = 128, Crop = new Rect(600, 400, 512, 384) },   // B2
            new Case { Width = 640, Height = 480, Skull = 600, Bright = 4095, White = 4095, Crop = Whole },
            new Case { Width = 101, Height = 77, Skull = 3000, Bright = 4095, White = 1000, Crop = new Rect(10, 12, 32, 16) },
            new Case { Width = 64, Height = 48, Skull = 40, Bright = 300, White = 37.5, Crop = new Rect(16, 8, 32, 24) },          // a fractional white
            new Case { Width = 7, Height = 5, Skull = 200, Bright = 4095, White = 255, Crop = Whole },
        };

        // At margin 1 the view (cut to the crop) and the still are pixel for pixel the frame the mp4 records, cut to the same crop
        // and whole, on dim, bright, saturating, odd-sized and fractional-white cases.
        [TestMethod]
        public void AtMarginOneTheViewAndStillAreTheRecordingPixelForPixel()
        {
            for (int seed = 0; seed < Cases.Length; seed++)
            {
                var c = Cases[seed];
                var frame = Frame(c.Width, c.Height, seed, c.Skull, c.Bright);
                var grab = Grab(frame, false, c.Crop, c.White);
                var shown = ZapitViewWhite.Shown(grab.View, grab.Still, c.White, 1.0);
                CollectionAssert.AreEqual(Bytes(grab.Image), Bytes(shown.View), "view, case " + seed);
                CollectionAssert.AreEqual(Bytes(Grab(frame, false, Whole, c.White).Image), Bytes(shown.Still), "still, case " + seed);
            }
        }

        // The margin is the view's only: at 2 the still is still the recording, and the view is count x 255 / (white x 2).
        [TestMethod]
        public void TheMarginScalesTheViewAndNeverTheStill()
        {
            var frame = Frame(640, 480, 7, 200, 4095);
            var grab = Grab(frame, false, Whole, 128);
            var shown = ZapitViewWhite.Shown(grab.View, grab.Still, 128, 2.0);
            CollectionAssert.AreEqual(Bytes(grab.Image), Bytes(shown.Still));
            CollectionAssert.AreNotEqual(Bytes(grab.Image), Bytes(shown.View));
            var expected = new IplImage(frame.Size, IplDepth.U8, 1);
            CV.ConvertScale(frame, expected, 255.0 / 256, 0);
            CollectionAssert.AreEqual(Bytes(expected), Bytes(shown.View));
            Assert.AreEqual(128, ZapitViewWhite.ToEightBit(Single(128), 256)[0, 0].Val0);
        }

        // The combinator: frames before the first margin take 1, later ones the latest margin, on the view alone.
        [TestMethod]
        public void TheCombinatorTakesTheLatestMarginForTheView()
        {
            var frame = Frame(64, 48, 3, 200, 4095);
            var grab = Grab(frame, false, Whole, 128);
            var node = new ZapitViewWhite { RecordingWhiteCounts = 128 };
            var shown = node.Process(Observable.Return(Tuple.Create(grab.View, grab.Still)), Observable.Return(2.0)).Wait();
            CollectionAssert.AreEqual(Bytes(ZapitViewWhite.Shown(grab.View, grab.Still, 128, 2.0).View), Bytes(shown.View));
            CollectionAssert.AreEqual(Bytes(grab.Image), Bytes(shown.Still));
            var first = node.Process(Observable.Return(Tuple.Create(grab.View, grab.Still)), Observable.Never<double>()).Wait();
            CollectionAssert.AreEqual(Bytes(grab.Image), Bytes(first.View));
        }

        // An 8-bit image passes as it is: a Mono8 frame's view and still, and a grid run's still (the camera's counts / 16).
        [TestMethod]
        public void AnEightBitImagePassesAsItIs()
        {
            var mono8 = new IplImage(new Size(8, 6), IplDepth.U8, 1);
            var grab = Grab(mono8, false, Whole, 128);
            var shown = ZapitViewWhite.Shown(grab.View, grab.Still, 128, 2.0);
            Assert.AreSame(grab.View, shown.View);
            Assert.AreSame(grab.Still, shown.Still);
            var grid = Grab(Frame(64, 48, 5, 200, 4095), true, Whole, 128);
            Assert.AreEqual(IplDepth.U8, grid.Still.Depth);
            Assert.AreSame(grid.Still, ZapitViewWhite.Shown(grid.View, grid.Still, 128, 2.0).Still);
        }

        [TestMethod]
        public void ARecordingWhiteOfZeroIsRefused()
        {
            var frame = Frame(8, 8, 1, 10, 10);
            try { ZapitViewWhite.Shown(frame, frame, 0, 1.0); Assert.Fail("no refusal"); }
            catch (ArgumentOutOfRangeException) { }
        }

        static IplImage Single(double counts)
        {
            var image = new IplImage(new Size(1, 1), IplDepth.U16, 1);
            image.SetReal(0, counts);
            return image;
        }
    }
}
