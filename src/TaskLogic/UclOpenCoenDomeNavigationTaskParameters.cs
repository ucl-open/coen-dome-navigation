using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using OpenRigs.Core;
using OpenRigs.Opto;
using OpenRigs.Trials;
using YamlDotNet.Serialization;

// The generated task parameters as the lab's conditioned task (OpenRigs.Trials TrialConditions builds its conditions) and
// opto task (OpenRigs.Opto OptoExperiment checks and draws its optogenetics). Explicit members, so neither SerializeToJson
// nor the YAML writer sees them; the bools the opto includes' selectors read are ignored by both.
namespace UclOpenCoenDomeNavigationTask
{
    partial class UclOpenCoenDomeNavigationTaskParameters : IConditionedTask, IOptoTask
    {
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions == null ? null : TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return Curriculum; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return Optogenetics != null && Optogenetics.On; } }

        IOptogenetics IOptoTask.Optogenetics { get { return Optogenetics; } }
        double IOptoTask.ItiMinSeconds { get { return TrialStructure.ItiMinSeconds; } }
        double IOptoTask.StimulusToResponseWindowSeconds { get { return TrialStructure.StimulusToResponseWindowSeconds; } }
        double? IOptoTask.ResponseWindowSeconds { get { return TrialStructure.ResponseWindowSeconds; } }
        double? IOptoTask.StimulusDurationSeconds { get { return Stimulus.DurationSeconds; } }
        double? IOptoTask.ResponseToStimulusOffSeconds { get { return Stimulus.ResponseToStimulusOffSeconds; } }
    }

    partial class OptogeneticsSettings : IOptogenetics
    {
        /// <summary>Whether the experiment has a device (ConnectOptoForTask's OptogeneticsExperiment).</summary>
        [JsonIgnore, YamlIgnore]
        public bool On { get { return Device != OptoDevice.None; } }

        /// <summary>Whether the device is Zapit-Bonsai (ConnectOptoForTask's Optogenetics).</summary>
        [JsonIgnore, YamlIgnore]
        public bool ZapitBonsai { get { return Device == OptoDevice.ZapitBonsai; } }

        /// <summary>Whether the device is MATLAB Zapit (ConnectOptoForTask's OptogeneticsMatlab).</summary>
        [JsonIgnore, YamlIgnore]
        public bool ZapitMatlab { get { return Device == OptoDevice.ZapitMatlab; } }

        OpenRigs.Opto.OptoDevice IOptogenetics.Device { get { return OptoChoices.Parse<OpenRigs.Opto.OptoDevice>(Device); } }
        OpenRigs.Opto.LaserEndMode IOptogenetics.LaserEnd { get { return OptoChoices.Parse<OpenRigs.Opto.LaserEndMode>(LaserEnd); } }
        string IOptogenetics.ZapitConditionsPath { get { return ZapitConditionsPath; } }
        double? IOptogenetics.LaserPowerMw { get { return LaserPowerMw; } }
        double IOptogenetics.LaserOnProbability { get { return LaserOnProbability; } }
        double IOptogenetics.LaserToStimulusSeconds { get { return LaserToStimulusSeconds; } }
        int IOptogenetics.TrialsBeforeLaser { get { return TrialsBeforeLaser; } }
        double? IOptogenetics.LaserDurationSeconds { get { return LaserDurationSeconds; } }
    }
}
