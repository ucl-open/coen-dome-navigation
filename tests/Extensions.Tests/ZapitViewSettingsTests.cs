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
    // ZapitView's recording white from ZapitRig, main.bonsai's RecordingWhite built with Bonsai's ExpressionTransform:
    // rig.yml's camera block's recordingWhiteCounts, or with no camera block (the lib's model allows none) its default,
    // never a null reference that stops the workflow.
    [TestClass]
    public class ZapitViewSettingsTests
    {
        [TestMethod]
        public void TheRecordingWhiteIsTheCameraBlocksOrItsDefaultWithNoCamera()
        {
            Assert.AreEqual(new ZapitCamera().RecordingWhiteCounts.ToString(), Settings(new Zapit()));
            Assert.AreEqual("4095", Settings(new Zapit()));
            Assert.AreEqual("128", Settings(new Zapit { Camera = new ZapitCamera { RecordingWhiteCounts = 128 } }));
        }

        // The RecordingWhiteCounts ZapitViewWhite is mapped from, for rig.yml's zapit block.
        static string Settings(Zapit zapit)
        {
            XNamespace scr = "clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions";
            var main = XDocument.Load(Path.Combine(Fixture.Repo(), "src", "main.bonsai"));
            var node = main.Descendants(scr + "Name").Single(n => n.Value == "RecordingWhite").Parent;
            var transform = new Bonsai.Scripting.Expressions.ExpressionTransform { Expression = node.Element(scr + "Expression").Value };
            var source = Expression.Constant(Observable.Return(zapit), typeof(IObservable<Zapit>));
            var built = transform.Build(new Expression[] { source });
            var settings = ((IObservable<object>)Expression.Lambda(built).Compile().DynamicInvoke()).Wait();
            return settings.GetType().GetProperty("RecordingWhiteCounts").GetValue(settings, null).ToString();
        }
    }
}
