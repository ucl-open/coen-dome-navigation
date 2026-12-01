using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reactive.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenRigs.Devices.Rigs;

namespace Extensions.Tests
{
    // Audit 1 Dec 2026: ZapitView's white settings from ZapitRig, main.bonsai's ViewWhiteSettings built with Bonsai's
    // ExpressionTransform: rig.yml's camera block's, or with no camera block (the lib's model allows none) its defaults,
    // never a null reference that stops the workflow.
    [TestClass]
    public class ZapitViewSettingsTests
    {
        [TestMethod]
        public void TheViewWhiteSettingsAreTheCameraBlocksOrItsDefaultsWithNoCamera()
        {
            var defaults = new ZapitCamera();
            Assert.AreEqual(defaults.ViewWhitePercentile + " " + defaults.ViewMinWhiteCounts, Settings(new Zapit()));
            Assert.AreEqual("97.3 16", Settings(new Zapit()));
            var camera = new ZapitCamera { ViewWhitePercentile = 99, ViewMinWhiteCounts = 40 };
            Assert.AreEqual("99 40", Settings(new Zapit { Camera = camera }));
        }

        // The WhitePercentile and MinWhiteCounts ZapitViewWhite is mapped from, for rig.yml's zapit block.
        static string Settings(Zapit zapit)
        {
            XNamespace scr = "clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions";
            var main = XDocument.Load(Path.Combine(Fixture.Repo(), "src", "main.bonsai"));
            var node = main.Descendants(scr + "Name").Single(n => n.Value == "ViewWhiteSettings").Parent;
            var transform = new Bonsai.Scripting.Expressions.ExpressionTransform { Expression = node.Element(scr + "Expression").Value };
            var source = Expression.Constant(Observable.Return(zapit), typeof(IObservable<Zapit>));
            var built = transform.Build(new Expression[] { source });
            var settings = ((IObservable<object>)Expression.Lambda(built).Compile().DynamicInvoke()).Wait();
            return settings.GetType().GetProperty("WhitePercentile").GetValue(settings, null) + " " + settings.GetType().GetProperty("MinWhiteCounts").GetValue(settings, null);
        }
    }
}
