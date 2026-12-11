using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using CoenRigs.Core;
using CoenRigs.Opto;
using CoenRigs.Trials;
using LaserEndMode = UclOpenCoenDomeNavigationTask.LaserEndMode;
using OptoDevice = UclOpenCoenDomeNavigationTask.OptoDevice;
using YamlDotNet.Serialization;

// The generated task parameters as the lab's conditioned task (CoenRigs.Trials TrialConditions builds its conditions) and
// opto task (CoenRigs.Opto OptoExperiment checks and draws its optogenetics). Explicit members, so neither SerializeToJson
// nor the YAML writer sees them; the bools the opto includes' selectors read are ignored by both. Every task value is a list
// (task.py Many), one entry per combination: these read its first, the combination's own on a combination (OptoExperiment
// checks every combination); TrialDraw.Check refuses an empty one first.
namespace UclOpenCoenDomeNavigationTask
{
    partial class UclOpenCoenDomeNavigationTaskParameters : IConditionedTask, IOptoTask
    {
        IList<ITrialCondition> IConditionedTask.Conditions { get { return TrialConditions == null ? null : TrialConditions.Cast<ITrialCondition>().ToList(); } }
        ICurriculum IConditionedTask.Stage { get { return Curriculum; } }
        bool IConditionedTask.OptogeneticsEnabled { get { return Optogenetics != null && Optogenetics.On; } }

        IOptogenetics IOptoTask.Optogenetics { get { return Optogenetics; } }
        double IOptoTask.ItiMinSeconds { get { return TrialStructure.ItiMinSeconds[0]; } }
        double IOptoTask.StimulusToResponseWindowSeconds { get { return TrialStructure.StimulusToResponseWindowSeconds[0]; } }
        double? IOptoTask.ResponseWindowSeconds { get { return TrialStructure.ResponseWindowSeconds[0]; } }
        double? IOptoTask.StimulusDurationSeconds { get { return Stimulus.DurationSeconds[0]; } }
        double? IOptoTask.ResponseToStimulusOffSeconds { get { return Stimulus.ResponseToStimulusOffSeconds[0]; } }
    }

    partial class OptogeneticsSettings : IOptogenetics
    {
        /// <summary>Whether the experiment has a device (ConnectOptoForTask's OptogeneticsExperiment).</summary>
        [JsonIgnore, YamlIgnore]
        public bool On { get { return Device != OptoDevice.None; } }

        /// <summary>Whether the device is Zapit-Bonsai (ConnectOptoForTask's Optogenetics).</summary>
        [JsonIgnore, YamlIgnore]
        public bool ZapitBonsai { get { return Device == OptoDevice.ZapitBonsai; } }

        CoenRigs.Trials.OptoDevice IOptogenetics.Device { get { return OptoChoices.Parse<CoenRigs.Trials.OptoDevice>(Device); } }
        CoenRigs.Trials.LaserEndMode IOptogenetics.LaserEnd { get { return OptoChoices.Parse<CoenRigs.Trials.LaserEndMode>(LaserEnd); } }
        string IOptogenetics.ZapitConditionsPath { get { return ZapitConditionsPath; } }
        double? IOptogenetics.LaserPowerMw { get { return LaserPowerMw[0]; } }
        double IOptogenetics.LaserOnProbability { get { return LaserOnProbability[0]; } }
        double IOptogenetics.LaserToStimulusSeconds { get { return LaserToStimulusSeconds[0]; } }
        int IOptogenetics.TrialsBeforeLaser { get { return TrialsBeforeLaser[0]; } }
        double? IOptogenetics.LaserDurationSeconds { get { return LaserDurationSeconds[0]; } }
    }
}
