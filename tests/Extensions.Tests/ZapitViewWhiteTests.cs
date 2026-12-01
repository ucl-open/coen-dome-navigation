using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCV.Net;

namespace Extensions.Tests
{
    // The view's brightening, moved from lib-open-rigs' camera (1 Dec 2026), against the camera's own code before the move.
    [TestClass]
    public class ZapitViewWhiteTests
    {
        // lib-open-rigs main 426e427, src/OpenRigs.Zapit/ZapitFrameDepth.cs: the stretch the camera applied to every Mono12
        // frame (StretchTop and ToEightBit as they were, written in C# 5; Split's experiment-frame path, its crop as Crop's).
        static class OldZapitFrameDepth
        {
            const double WhitePercentile = 97.3;
            const double MinTop = 16;

            static double StretchTop(IplImage image)
            {
                if (image.Depth != IplDepth.U16 || image.Channels != 1) return 0;
                using (var small = new IplImage(new Size(Math.Max(1, image.Width / 8), Math.Max(1, image.Height / 8)), IplDepth.U16, 1))
                {
                    CV.Resize(image, small, SubPixelInterpolation.Area);
                    var raw = new short[small.Width * small.Height];
                    for (int y = 0; y < small.Height; y++)
                        Marshal.Copy(small.ImageData + y * small.WidthStep, raw, y * small.Width, small.Width);
                    var values = Array.ConvertAll(raw, v => (ushort)v);
                    Array.Sort(values);
                    return Math.Max(MinTop, values[(int)Math.Round((values.Length - 1) * WhitePercentile / 100.0)]);
                }
            }

            static IplImage ToEightBit(IplImage image, double top)
            {
                var eight = new IplImage(image.Size, IplDepth.U8, 1);
                CV.ConvertScale(image, eight, top > 0 ? 255.0 / top : 1.0, 0);
                return eight;
            }

            // An experiment frame (no grid run) as the old camera gave it: the shown frame cut to the crop, and the still.
            public static void Split(IplImage image, Rect crop, out IplImage shown, out IplImage still)
            {
                shown = ToEightBit(image, StretchTop(image));
                still = shown;
                shown = Cut(shown, crop);
            }
        }

        static IplImage Cut(IplImage image, Rect crop)
        {
            if (crop.Width == 0) return image;
            var cut = new IplImage(new Size(crop.Width, crop.Height), image.Depth, image.Channels);
            CV.Copy(image.GetSubRect(crop), cut);
            return cut;
        }

        static byte[] Bytes(IplImage image)
        {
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

        // At the defaults (97.3, 16 counts, margin 1) the view and still are pixel for pixel the old camera's, on dim, bright,
        // dark (the floor) and odd-sized frames, whole and cropped.
        [TestMethod]
        public void AtTheDefaultsTheViewAndStillAreTheOldCamerasPixelForPixel()
        {
            var cases = new[]
            {
                new { Width = 1936, Height = 1216, Skull = 46, Bright = 4095, Crop = new Rect(600, 400, 512, 384) },   // B2: peak about 46
                new { Width = 640, Height = 480, Skull = 600, Bright = 4095, Crop = new Rect(0, 0, 0, 0) },
                new { Width = 101, Height = 77, Skull = 3000, Bright = 4095, Crop = new Rect(10, 12, 32, 16) },
                new { Width = 64, Height = 48, Skull = 5, Bright = 5, Crop = new Rect(16, 8, 32, 24) },               // lights off: the floor
                new { Width = 7, Height = 5, Skull = 200, Bright = 4095, Crop = new Rect(0, 0, 0, 0) },              // smaller than 8 x 8
            };
            for (int seed = 0; seed < cases.Length; seed++)
            {
                var c = cases[seed];
                var frame = Frame(c.Width, c.Height, seed, c.Skull, c.Bright);
                IplImage oldShown, oldStill;
                OldZapitFrameDepth.Split(frame, c.Crop, out oldShown, out oldStill);
                var shown = ZapitViewWhite.Shown(frame, Cut(frame, c.Crop), frame, 97.3, 16, 1.0);
                Assert.AreEqual(IplDepth.U8, shown.View.Depth);
                CollectionAssert.AreEqual(Bytes(oldShown), Bytes(shown.View), "view, case " + seed);
                CollectionAssert.AreEqual(Bytes(oldStill), Bytes(shown.Still), "still, case " + seed);
            }
        }

        // The margin multiplies white: each pixel is its count x 255 / (white x margin), so 1.25 shows 80 % as bright (a skull
        // at 240 of 255 at margin 1 comes to 192); 255 stays the ceiling. An 8-bit still (a grid run's) passes as it is.
        [TestMethod]
        public void TheMarginScalesTheWhite()
        {
            var frame = Frame(640, 480, 7, 46, 4095);
            var white = ZapitViewWhite.White(frame, 97.3, 16);
            var one = Bytes(ZapitViewWhite.Shown(frame, frame, frame, 97.3, 16, 1.0).View);
            var dimmer = ZapitViewWhite.Shown(frame, frame, frame, 97.3, 16, 1.25);
            var expected = new IplImage(frame.Size, IplDepth.U8, 1);
            CV.ConvertScale(frame, expected, 255.0 / (white * 1.25), 0);
            CollectionAssert.AreEqual(Bytes(expected), Bytes(dimmer.View));
            var counts = new ushort[frame.Width * frame.Height];
            var raw = new short[frame.Width];
            for (int y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(frame.ImageData + y * frame.WidthStep, raw, 0, frame.Width);
                for (int x = 0; x < frame.Width; x++) counts[y * frame.Width + x] = (ushort)raw[x];
            }
            var dim = Bytes(dimmer.View);
            for (int i = 0; i < one.Length; i++)
            {
                if (counts[i] <= white) Assert.AreEqual(0.8 * one[i], dim[i], 1.0, "pixel " + i);   // unsaturated at margin 1
                else Assert.IsTrue(dim[i] <= 255 && dim[i] >= Math.Min(255, (int)Math.Round(0.8 * 255) - 1));
            }
            Assert.AreEqual(192, ZapitViewWhite.ToEightBit(Single(240 * white / 255.0), white * 1.25)[0, 0].Val0, 1.0);

            var grid = new IplImage(new Size(4, 4), IplDepth.U8, 1);
            Assert.AreSame(grid, ZapitViewWhite.Shown(frame, frame, grid, 97.3, 16, 1.25).Still);
        }

        static IplImage Single(double counts)
        {
            var image = new IplImage(new Size(1, 1), IplDepth.U16, 1);
            image.SetReal(0, Math.Round(counts));
            return image;
        }
    }
}
