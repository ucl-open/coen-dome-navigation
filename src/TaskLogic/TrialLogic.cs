using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Trials;
using CoenRigs.Opto;
using CoenRigs.Zapit;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Reactive.Linq;
using CoenRigs.Rigs;
using UclOpenCoenDomeNavigationTask;
using YamlDotNet.RepresentationModel;
using BuiltTrialCondition = CoenRigs.Trials.BuiltTrialCondition<UclOpenCoenDomeNavigationTask.UclOpenCoenDomeNavigationTaskParameters>;
using OptoDevice = CoenRigs.Trials.OptoDevice;
// stimulusCutoff.stimulus's entries (Bonsai.Sgen names the entry enum Stimulus2, Stimulus being the stimulus block's class).
using CutoffStimulus = UclOpenCoenDomeNavigationTask.Stimulus2;

// The task in tested C#: each trial's draw, its timing and its run along the virtual track, as the rules
// lib-coen-rigs' TrialLoop runs on the Harp clock (RunTrials). main.bonsai drives the hardware from the loop's events;
// tests\Extensions.Tests runs the same loop and rules on stand-in clocks.

/// <summary>
/// The distance along the track in wheel cm: the distance run since the trial's start, less the furthest the mouse has run
/// backwards (it cannot go behind the start), and no more than the track's length (Tom Childs' TrialDistFloor).
/// </summary>
public class VirtualTrack
{
    readonly double length;
    readonly double startCm;
    double floor;

    public VirtualTrack(double lengthCm, double startWheelCm)
    {
        length = lengthCm;
        startCm = startWheelCm;
    }

    public double Position { get; private set; }

    public double Update(double wheelCm)
    {
        var run = wheelCm - startCm;
        floor = Math.Min(floor, run);
        Position = Math.Min(run - floor, length);
        return Position;
    }

    public bool AtEnd { get { return Position >= length; } }
}

/// <summary>One trial as drawn: the lab's conditioned trial (lib-coen-rigs ConditionedTrial, the trial log's shared columns) and
/// this task's own draws; every other value the rules read from its combination (values), each task value a list whose one
/// entry the combination holds ([0]).</summary>
public class Trial : ConditionedTrial, ISpoutTrial
{
    public double trackLengthWheelCm;   // wheel cm to the track's end: the drawn track cm / the combination's track.wheelGain
    public double cutoffFraction;       // a cutoff trial's track fraction (stimulusCutoff.trackFraction); NaN: every stimulus stays on
    public bool auditoryCutoff;         // on a cutoff trial, whether the tone switches off (stimulusCutoff.stimulus)
    public bool visualCutoff;           // and the grating
    internal UclOpenCoenDomeNavigationTaskParameters values;  // its combination's values, which the rules read per trial

    /// <summary>Whether its spouts stay where Ready put them (spouts.alwaysIn).</summary>
    public bool SpoutsAlwaysIn { get { return values.Spouts.AlwaysIn[0]; } }

    /// <summary>Where the spouts go at its SpoutsIn cue: the left spout alone; with spouts.alwaysIn both in, where Ready put them,
    /// so the stage does not move.</summary>
    public LickSpoutCommand SpoutsInCommand { get { return SpoutsAlwaysIn ? LickSpoutCommand.SpoutsIn : LickSpoutCommand.LeftOnly; } }

    /// <summary>The track's length drawn for it, in track cm.</summary>
    public double TrackLengthCm { get { return values.Track.LengthCm[0]; } }

    /// <summary>Track cm per wheel cm, its combination's track.wheelGain.</summary>
    public double WheelGain { get { return values.Track.WheelGain[0]; } }
}

/// <summary>A trial's outcome (lib-coen-rigs' TrialOutcome): its row, the reward at the left valve, the penalty sound at the
/// trial's level and its flash (PlayPenaltyFlash), the timeout before the next interval, and the
/// reward tone's level (PlayRewardTone).</summary>
public class TrialOutcome : CoenRigs.Trials.TrialOutcome<TrialRow>
{
    public TrialOutcome(TrialRow row, double penaltyLevelDbfs, double penaltyFlashRateHz, double rewardToneLevelDbfs) : base(row, "left", penaltyLevelDbfs, penaltyFlashRateHz)
    {
        RewardToneLevelDbfs = rewardToneLevelDbfs;
    }

    /// <summary>The trial's reward.tone.levelDbfs in dBFS RMS, NaN when mute: what PlayRewardTone plays a rewarded outcome at.</summary>
    public double RewardToneLevelDbfs { get; private set; }
}

/// <summary>
/// This task's rules for lib-coen-rigs' TrialLoop, with everything fixed for the experiment that the trials are
/// drawn from and run on. The loop times each trial: its interval from the last outcome plus its timeout when penalised
/// (trial 1 from the first clock tick), the experiment's opto device (optogenetics.device; CoenRigs.Opto OptoExperiment)
/// armed during it once the last trial's trigger line has fallen, the trial start (step 0) at the interval's end less the lead, max(laserToStimulusSeconds,
/// -spouts.stimulusToSpoutsInSeconds unless alwaysIn, 0), or later until the quiet waits hold, the SpoutsIn cue stimulusToSpoutsInSeconds
/// from the first pip and the SpoutsOut cue spouts.rewardConsumptionSeconds into the next interval (CoenRigs.Trials Spouts), the
/// trigger laserToStimulusSeconds before the first pip, the first pip the lead after the start, and the StimulusOff
/// (StimulusTiming: the stimulus block). These rules run the trial along the virtual track: a pip every 50 ms on the trial
/// start's grid, the left spout's licks from the first pip, the end of the track, and the outcome; after the outcome, until
/// the StimulusOff, the tone and grating go on following the wheel and the auto-progress (AfterOutcome).
/// </summary>
public class TrialRules : ITrialRules<Trial, StimulusFrame, TrialOutcome>, IStimulusAfterOutcome<Trial, StimulusFrame>, IOptoRules
{
    public const double StepSeconds = 0.05;       // task.py STEP_SECONDS

    readonly UclOpenCoenDomeNavigationTaskParameters task;
    readonly Sweep sweep;
    readonly TrialDraw draw;
    VirtualTrack track;
    StimulusFrame last;
    int nextStep, wrongLicks;
    double auditoryCutoffPositionCm, visualCutoffPositionCm;  // where each switched off this trial, in track cm; NaN: it never did
    double cutoffTime;  // the first step's Harp time at which a cutoff left neither the tone nor the grating playing; NaN: none
    bool ended;         // the outcome has come: a stimulus cut off stays off (AfterOutcome)

    /// <summary>The rules for a task file's text on rig.yml (its speakerArray places initialAzimuthDeg; its zapit block
    /// the opto checks), with the Zapit bank loaded at Go (null: none) and whether ZapitDaq opened at launch; throws naming every
    /// problem (TrialDraw.CheckTask, OptoExperiment.Create).</summary>
    public TrialRules(string taskText, Sweep sweep, LabRig rig, ZapitBank bank, bool zapitDaqOpen)
    {
        this.sweep = sweep;
        draw = new TrialDraw(taskText, sweep, rig, bank, zapitDaqOpen);
        task = draw.Task;
    }

    /// <summary>The rules for a task file's text (TaskText), as the constructor.</summary>
    public static TrialRules Create(string taskText, Sweep sweep, LabRig rig, ZapitBank bank, bool zapitDaqOpen)
    {
        return new TrialRules(taskText, sweep, rig, bank, zapitDaqOpen);
    }

    /// <summary>The stage as code-version (S03A-k7f2) from the task file's curriculum, which the check has found well formed.</summary>
    public string CurriculumStage { get { return task.Curriculum.Code + "-" + task.Curriculum.Version; } }

    /// <summary>The highest tone the task's conditions can draw (CoenRigs.Trials MaxSoundLevel.Of), for the pips' peak check (LayOutPips).</summary>
    public MaxSoundLevel MaxStimulusLevel { get { return MaxSoundLevel.Of(draw.Conditions, t => t.AuditoryStimulus.InitialLevelDbfs[0]); } }

    /// <summary>The highest penalty.incorrect.sound.levelDbfs or penalty.noResponse.sound.levelDbfs any condition can draw (NaN:
    /// every one mute), PlayPenaltySound's buffer level.</summary>
    public double MaxPenaltyLevelDbfs { get { return MaxSoundLevel.Of(draw.Conditions, t => t.Penalty.Incorrect.Sound.LevelDbfs[0], t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Sound.LevelDbfs[0]).LevelDbfs; } }

    /// <summary>The penalty flashes the weighted conditions can draw (CoenRigs.Trials PenaltyFlashRules), checked at Go by
    /// PlayPenaltyFlash against the penalty sound's length.</summary>
    public PenaltyFlashRules PenaltyFlashes { get { return PenaltyFlashRules.Of(draw.Conditions, t => Cost(t.Penalty.Incorrect), t => Cost(t.Penalty.NoResponse)); } }

    /// <summary>The highest reward.tone.levelDbfs any condition can draw (NaN: every one mute), PlayRewardTone's buffer level.</summary>
    public double MaxRewardToneLevelDbfs { get { return MaxSoundLevel.Of(draw.Conditions, t => t.Reward.Tone.LevelDbfs[0]).LevelDbfs; } }

    // One penalty kind's cost in a combination (CoenRigs.Trials Penalties.Of); null for a null kind.
    static ResolvedPenalty Cost(PenaltyCost kind)
    {
        return kind == null ? null : Penalties.Of(kind.TimeoutSeconds[0], kind.Sound.LevelDbfs[0], kind.Flash.Brightness[0], kind.Flash.RateHz[0]);
    }

    /// <summary>Settings_Combinations' text (CoenRigs.Trials TrialConditions.CombinationsJson): every combination built at Go, each a row the trial
    /// log's trialCombinationId names; logged by ConditionedTaskLogs in the Logging group.</summary>
    public string CombinationsJson { get { return TrialConditions.CombinationsJson(task, draw.Conditions, TrialDraw.Schema); } }

    /// <summary>The seed every draw follows from (TrialDraw.Seed: the task's rngSeed, or one drawn at Go when it is null),
    /// logged once at trial 1's start (LogRngSeed).</summary>
    public int Seed { get { return draw.Seed; } }

    /// <summary>The laser with a device (OptoExperiment.Laser: until the outcome, at most the cap derived at Go; the trigger line
    /// only rises with one); null with none.</summary>
    public LaserTiming Laser { get { return draw.Opto.Laser; } }

    /// <summary>The experiment's opto device (optogenetics.device), which ZapitOpto and OptoTrials run it on.</summary>
    public OptoDevice OptoDevice { get { return draw.Opto.Device; } }

    /// <summary>The ZapitTrigger line's pulse width in ms, derived from the task (OptoExperiment.TriggerPulseWidthMs; 0 with device
    /// none), which OptoTrials writes at Go.</summary>
    public int TriggerPulseWidthMs { get { return draw.Opto.TriggerPulseWidthMs; } }

    public Trial Draw(TrialOutcome previous)
    {
        return draw.Next();
    }

    /// <summary>The first pip's step after the trial start: the lead (TrialLoop.Lead: max(laserToStimulusSeconds,
    /// -spouts.stimulusToSpoutsInSeconds unless the spouts are always in (Spouts.Cues), 0), each whole steps), in steps, in every experiment.</summary>
    public static int FirstPipStep(Trial trial)
    {
        var spouts = trial.values.Spouts;
        var lead = Math.Max(trial.values.Optogenetics.LaserToStimulusSeconds[0], spouts.AlwaysIn[0] ? 0 : -spouts.StimulusToSpoutsInSeconds[0]);
        return Math.Max((int)Math.Round(lead / StepSeconds), 0);
    }

    public TrialTiming Timing(Trial trial)
    {
        var structure = trial.values.TrialStructure;
        var spouts = trial.values.Spouts;
        var stimulus = trial.values.Stimulus;
        return new TrialTiming
        {
            ItiSeconds = trial.itiSeconds,
            // The lead applies in every experiment, so timing never reveals Zapit.
            LaserToStimulusSeconds = trial.values.Optogenetics.LaserToStimulusSeconds[0],
            LickQuietSeconds = structure.LickQuietSeconds[0],
            WheelQuietSeconds = structure.WheelQuietSeconds[0],
            WheelQuietCm = structure.WheelQuietCm[0],
            // Every trial of an experiment with a device is sent a condition; laser-off trials at 0 mW (Pip, decision 11).
            Laser = draw.Opto.On,
            ResponseDelaySeconds = structure.StimulusToResponseWindowSeconds[0],
            ResponseWindowSeconds = structure.ResponseWindowSeconds[0] ?? double.PositiveInfinity,
            // The spouts' cues (SpoutCommands moves them; with alwaysIn only the SpoutsIn cue's SpoutsIn, where they already are, and no lead).
            Cues = Spouts.Cues(spouts.StimulusToSpoutsInSeconds[0], spouts.AlwaysIn[0], spouts.RewardConsumptionSeconds[0]),
            StimulusDurationSeconds = stimulus.DurationSeconds[0] ?? double.NaN,
            ResponseToStimulusOffSeconds = stimulus.ResponseToStimulusOffSeconds[0]
        };
    }

    public void Start(Trial trial, TrialTimes times, double wheelCm)
    {
        var wheel = double.IsNaN(wheelCm) ? 0 : wheelCm;
        track = new VirtualTrack(trial.trackLengthWheelCm, wheel);
        track.Update(wheel);
        nextStep = FirstPipStep(trial);
        wrongLicks = 0;
        last = null;
        auditoryCutoffPositionCm = double.NaN;
        visualCutoffPositionCm = double.NaN;
        cutoffTime = double.NaN;
        ended = false;
    }

    public void Stimulus(Trial trial, TrialTimes times, ICollection<StimulusFrame> updates)
    {
        // The stimulus's tick is the first pip (the lead is whole steps): Tick plays it.
    }

    /// <summary>A pip every 50 ms on the trial start's grid; after a gap in the Harp clock only the latest step due, the
    /// missed pips not played at once. An auto-reward trial ends on the pip that reaches the reward zone's floor.</summary>
    public TrialOutcome Tick(Trial trial, TrialTimes times, ICollection<StimulusFrame> updates)
    {
        if (!Step(trial, times, updates)) return null;
        return trial.autoReward && last.Row.auditoryFrequencyHz >= trial.values.RewardZoneMinHz[0] ? End(trial, "rewardZoneReached", times) : null;
    }

    /// <summary>After the outcome, until the loop's StimulusOff (stimulus.responseToStimulusOffSeconds after it, or
    /// durationSeconds after the first pip): the tone and grating go on following the wheel and the auto-progress, a pip every
    /// 50 ms on the trial's grid, held at the track's end; a stimulus cut off stays off. Never ends the trial.</summary>
    public void AfterOutcome(Trial trial, TrialTimes times, double wheelCm, ICollection<StimulusFrame> updates)
    {
        if (!double.IsNaN(wheelCm)) track.Update(wheelCm);
        Step(trial, times, updates);
    }

    // The pip due at times.Now, if a new step has come: true when it was played (last).
    bool Step(Trial trial, TrialTimes times, ICollection<StimulusFrame> updates)
    {
        var due = Math.Max((int)Math.Floor((times.Now - times.TrialStartTime + 1e-9) / StepSeconds), FirstPipStep(trial));
        if (due < nextStep) return false;
        nextStep = due + 1;
        // Past stimulus.durationSeconds from the first pip the stimulus is off (the loop's StimulusOff): silent and hidden.
        var duration = trial.values.Stimulus.DurationSeconds[0];
        var timedOff = duration.HasValue && times.Now >= times.StimulusOnsetTime + duration.Value - TrialLoop.Tolerance;
        last = Frame(trial, due, timedOff);
        // A cutoff leaves neither stimulus playing from this step on (every playing stimulus listed): commanded off at the
        // step's moment on the pip grid.
        var cut = !double.IsNaN(auditoryCutoffPositionCm) || !double.IsNaN(visualCutoffPositionCm);
        if (!timedOff && cut && double.IsNaN(cutoffTime) && double.IsNaN(last.Row.auditoryLevelDbfs) && !(last.Row.visualContrast > 0))
            cutoffTime = times.TrialStartTime + due * StepSeconds;
        updates.Add(last);
        return true;
    }

    /// <summary>The left spout's licks count from the response window's opening (stimulusToResponseWindowSeconds after the first pip):
    /// an auto-reward trial's licks are ignored.</summary>
    public TrialOutcome Lick(Trial trial, int spout, TrialTimes times, ICollection<StimulusFrame> updates)
    {
        if (spout != 0 || last == null || trial.autoReward || !times.Responding) return null;
        if (OnTarget(trial, last.Row.auditoryFrequencyHz)) return End(trial, "correctLick", times);
        wrongLicks++;
        var limit = trial.values.WrongLickLimit[0];
        return limit > 0 && wrongLicks >= limit ? End(trial, "wrongLickLimit", times) : null;
    }

    /// <summary>The track's position from the trial start, and the trial's end at the end of the track (during the lead too).
    /// On an auto-reward trial the next pip ends it instead: the track's end is the track's top tone, above every reward floor,
    /// so that pip reaches the zone (rewardZoneReached), as a mouse running past the floor between two pips expects.</summary>
    public TrialOutcome Wheel(Trial trial, double cm, TrialTimes times, ICollection<StimulusFrame> updates)
    {
        track.Update(cm);
        return !trial.autoReward && track.AtEnd ? End(trial, "trackEnd", times) : null;
    }

    /// <summary>responseWindowSeconds from the response window's opening.</summary>
    public TrialOutcome ResponseEnd(Trial trial, TrialTimes times)
    {
        return End(trial, "responseWindowEnd", times);
    }

    StimulusFrame Frame(Trial trial, int step, bool timedOff)
    {
        // The mouse's place on the track, from the wheel alone (wheel cm over the trial's wheel cm to the end, so gain
        // included); the stimulus's progress adds the auto-progress since the trial start. Tone and grating are
        // both set from that one progress, so they stay in step.
        var position = track.Position;
        var fraction = trial.trackLengthWheelCm > 0 ? position / trial.trackLengthWheelCm : 0;
        var progress = Math.Max(0, Math.Min(1, fraction + trial.values.Track.AutoProgressPerSecond[0] * step * StepSeconds));
        var hz = sweep.FrequencyAt(progress);
        var visual = trial.values.VisualStimulus;
        var gratingStart = visual.InitialSpatialFrequencyCpd[0];
        var grating = gratingStart * Math.Pow(visual.TrackEndSpatialFrequencyCpd[0] / gratingStart, progress);
        // A cutoff trial's listed stimuli switch off once the mouse has run its fraction of the track; after the outcome
        // one cut off stays off.
        var off = !double.IsNaN(trial.cutoffFraction) && Math.Round(fraction, 3) >= trial.cutoffFraction;
        var auditoryCut = off && trial.auditoryCutoff || ended && !double.IsNaN(auditoryCutoffPositionCm);
        var visualCut = off && trial.visualCutoff || ended && !double.IsNaN(visualCutoffPositionCm);
        var trackCm = position * trial.WheelGain;
        if (auditoryCut && double.IsNaN(auditoryCutoffPositionCm)) auditoryCutoffPositionCm = trackCm;
        if (visualCut && double.IsNaN(visualCutoffPositionCm)) visualCutoffPositionCm = trackCm;
        // A stimulus off (cut, or past stimulus.durationSeconds) plays nothing: the tone logged at level NaN in each pip's row.
        var contrast = visualCut || timedOff ? 0 : trial.visualInitialContrast;
        var level = auditoryCut || timedOff ? double.NaN : trial.auditoryInitialLevelDbfs;
        return new StimulusFrame
        {
            Row = new StimulusStateRow { trialNumber = trial.trialNumber, positionCm = trackCm, auditoryFrequencyHz = hz, auditoryLevelDbfs = level, visualSpatialFrequencyCpd = grating, visualContrast = contrast },
            PipIndex = sweep.PipIndexOf(hz),
            AuditoryGain = sweep.GainOf(level),
            SpeakerChannel = trial.speakerChannel,
            Grating = new GratingState { SpatialFrequencyCpd = grating, Opacity = contrast > 0 ? 1 : 0, Contrast = trial.visualInitialContrast, PhaseRad = trial.visualPhaseRad }
        };
    }

    static bool OnTarget(Trial trial, double hz)
    {
        return hz >= trial.values.RewardZoneMinHz[0] && hz <= trial.values.RewardZoneMaxHz[0];
    }

    /// <summary>The outcome (Tom Childs' ProcessTrialEnd): a trial that ends on a lick in the zone or the zone reached
    /// is rewarded; one that runs out of time or track in the zone is penalised, as is one ending outside it. Reaching the
    /// zone is the floor alone, as in Tom's FreqAboveThreshold: a fast stage's tone (high wheelGain or auto-progress) can
    /// pass the ceiling on the step it crosses the floor, and is rewarded.</summary>
    TrialOutcome End(Trial trial, string reason, TrialTimes times)
    {
        var hz = last != null ? last.Row.auditoryFrequencyHz : 0;
        var onTarget = reason == "rewardZoneReached" || OnTarget(trial, hz);
        var ranOut = reason == "responseWindowEnd" || reason == "trackEnd";
        var rewarded = onTarget && (reason == "correctLick" || reason == "rewardZoneReached");
        var penalised = !onTarget || ranOut;
        var p = trial.values;
        // What a penalised trial costs by its kind, resolved once for the row's timeout and flash and the sound's level: a trial
        // that ran out (a miss) penalty.noResponse's, else penalty.incorrect's (Go refuses noResponse null: misses are penalised).
        var cost = ranOut ? Cost(p.Penalty.NoResponse) : Cost(p.Penalty.Incorrect);
        // The shared block (trialNumber, the times, rewardOfferedUl, rewarded, the penalty, the laser) is lib-coen-rigs';
        // the conditions, stimulus and autoReward blocks are the trial's (ConditionedTrial). Distances in track cm.
        var row = SharedTrialColumns.Fill(new TrialRow
        {
            trialType = trial.trialType,
            // The zone reached is an auto-reward trial's (its licks ignored): the auto-reward answered it, outcome auto.
            outcome = reason == "rewardZoneReached" ? TrialOutcomes.Auto : rewarded ? TrialOutcomes.Correct : ranOut ? TrialOutcomes.NoResponse : TrialOutcomes.Incorrect,
            trialConditionId = trial.trialConditionId,
            trialCombinationId = trial.trialCombinationId,
            visualInitialContrast = trial.visualInitialContrast,
            visualPhaseRad = trial.visualPhaseRad,
            auditoryInitialLevelDbfs = trial.auditoryInitialLevelDbfs,
            auditoryInitialAzimuthDeg = trial.auditoryInitialAzimuthDeg,
            auditoryInitialElevationDeg = trial.auditoryInitialElevationDeg,
            autoReward = trial.autoReward,
            outcomeReason = reason,
            trackLengthCm = trial.TrackLengthCm,
            outcomePositionCm = track.Position * trial.WheelGain,
            auditoryOutcomeFrequencyHz = hz,
            visualOutcomeSpatialFrequencyCpd = last != null ? last.Row.visualSpatialFrequencyCpd : 0,
            auditoryCutoffPositionCm = auditoryCutoffPositionCm,
            visualCutoffPositionCm = visualCutoffPositionCm
        }, trial, times, trial.rewardOfferedUl, rewarded, penalised, cost.TimeoutSeconds, cost.Flash.Brightness);
        // stimulusOffTime is the loop's (StimulusTiming), or a cutoff's step where neither stimulus plays when that is earlier.
        if (!double.IsNaN(cutoffTime) && !(row.stimulusOffTime <= cutoffTime)) row.stimulusOffTime = cutoffTime;
        ended = true;
        return new TrialOutcome(row, cost.LevelDbfs, cost.Flash.RateHz, SoundLevels.Parse(p.Reward.Tone.LevelDbfs[0]));
    }
}

/// <summary>Draws every trial of an experiment from one random stream seeded with the task's rngSeed.</summary>
public class TrialDraw
{
    /// <summary>What the draw reads from the task schema (TaskSchema, generated).</summary>
    public static readonly ConditionsSchema Schema = new ConditionsSchema(TaskSchema.ExperimentFields, TaskSchema.ListFields, TaskSchema.MaxCombinations, TaskSchema.TrialTypes);

    /// <summary>Each trial condition as drawn (CoenRigs.Trials TrialConditions.Build, the Python build's rule): its set and
    /// pairs over the task's text, every combination read back, each combination's Id its row in Settings_Combinations. Adds a
    /// problem for each condition that cannot be built, and returns null then.</summary>
    public static List<BuiltTrialCondition> BuildConditions(string taskText, UclOpenCoenDomeNavigationTaskParameters task, List<string> problems)
    {
        return TrialConditions.Build(taskText, task, t => TaskYaml.Read<UclOpenCoenDomeNavigationTaskLogic>(t).TaskParameters, Schema, problems);
    }

    readonly UclOpenCoenDomeNavigationTaskParameters task;
    readonly EqualisedSpeakerArray speakers;
    readonly List<BuiltTrialCondition> conditions;
    readonly Random random;
    int drawn;

    /// <summary>The seed the random stream started from: the task's rngSeed, or one drawn when it is null.</summary>
    public int Seed { get; private set; }

    /// <summary>The experiment's optogenetics (CoenRigs.Opto OptoExperiment): the device, the lead, the laser until the outcome
    /// capped at the longest trigger to response window's close plus 0.25 s, the limits, and each trial's draw.</summary>
    public OptoExperiment Opto { get; private set; }

    /// <summary>The draw for the task file's text (TaskText), checked by CheckTask, on rig.yml (null: no speakers, no zapit
    /// block), its optogenetics checked by OptoExperiment.Create (see TrialRules' constructor).</summary>
    public TrialDraw(string taskText, Sweep sweep, LabRig rig, ZapitBank bank, bool zapitDaqOpen)
    {
        speakers = rig == null ? null : rig.SpeakerArray;
        conditions = CheckTask(taskText, sweep, speakers, out task);
        Opto = OptoExperiment.Create(task, conditions, rig, bank, zapitDaqOpen);
        if (Opto.Problems.Count > 0) throw new InvalidOperationException("The task cannot be run: " + string.Join("; ", Opto.Problems) + ".");
        Seed = RngSeed.Resolve(task.RngSeed);
        random = new Random(Seed);
    }

    static IEnumerable<TrialConditionCombination<UclOpenCoenDomeNavigationTaskParameters>> Weighted(IEnumerable<BuiltTrialCondition> conditions)
    {
        return conditions.Where(c => c.Weight > 0).SelectMany(c => c.Combinations);
    }

    /// <summary>The conditions as built at Go, in trialConditions' order.</summary>
    public IList<BuiltTrialCondition> Conditions { get { return conditions; } }

    /// <summary>The task as read from its text (ReadTask's reader).</summary>
    public UclOpenCoenDomeNavigationTaskParameters Task { get { return task; } }

    /// <summary>Checks the task file's text can be run with the sweep and gives the task as read (ReadTask's reader) and its
    /// conditions as drawn (BuildConditions, over the text as written): its curriculum (the only record of the stage, filled by
    /// app-rig-control) is present and well formed, and what pydantic would check (Bonsai reads the task file without it) and what
    /// only the sweep can say holds on the task and every combination of every condition; throws naming every problem.</summary>
    public static List<BuiltTrialCondition> CheckTask(string taskText, Sweep sweep, EqualisedSpeakerArray speakers, out UclOpenCoenDomeNavigationTaskParameters task)
    {
        task = TaskYaml.Read<UclOpenCoenDomeNavigationTaskLogic>(taskText).TaskParameters;
        var curriculumProblem = CurriculumCheck.Problem(task.Curriculum);
        if (curriculumProblem != null) throw new InvalidOperationException("The task file's curriculum " + curriculumProblem + ": app-rig-control fills it from the Mouse Curriculum at launch.");
        var problems = new List<string>();
        Check(problems, task, sweep, speakers);
        var built = problems.Count == 0 ? BuildConditions(taskText, task, problems) : null;
        if (built != null)
        {
            // Every combination of every condition, each problem named by its condition and picks.
            foreach (var condition in built)
            {
                foreach (var combination in condition.Combinations)
                {
                    var own = new List<string>();
                    Check(own, combination.Task, sweep, speakers);
                    problems.AddRange(own.Select(p => condition.Where + (combination.Picks.Length == 0 ? "" : " with " + combination.Picks) + ": " + p));
                }
            }
            // Between a trial and the next, across the weighted combinations (task.py between_trials): the stimulus off before
            // the soonest next one's, its soonest outcome the response window's opening.
            var weighted = Weighted(built).Select(c => c.Task).ToList();
            if (weighted.Count > 0 && problems.Count == 0)
            {
                problems.AddRange(StimulusTiming.BetweenTrialsProblems(weighted.Select(t => t.Stimulus.DurationSeconds[0]), weighted.Select(t => t.TrialStructure.StimulusToResponseWindowSeconds[0]), weighted.Select(t => t.Stimulus.ResponseToStimulusOffSeconds[0]), weighted.Select(t => t.TrialStructure.ItiMinSeconds[0]), weighted.Min(t => MinOutcomeToItiSeconds(t))));
                problems.AddRange(Spouts.BetweenTrialsProblems(weighted.Select(t => t.Spouts.StimulusToSpoutsInSeconds[0]), weighted.Select(t => t.Spouts.AlwaysIn[0]), weighted.Select(t => t.Spouts.RewardConsumptionSeconds[0]), weighted.Select(t => t.TrialStructure.ItiMinSeconds[0])));
            }
        }
        if (problems.Count > 0) throw new InvalidOperationException("The task cannot be run: " + string.Join("; ", problems.Distinct()) + ".");
        return built;
    }

    /// <summary>The shortest outcome to next interval a trial of <paramref name="task"/> can have: the shortest penalty timeout
    /// among the outcomes that can occur, 0 where a reward can come. Every trial here can be rewarded (a lick in the zone, or
    /// auto-reward), so 0 (task.py min_outcome_to_iti).</summary>
    public static double MinOutcomeToItiSeconds(UclOpenCoenDomeNavigationTaskParameters task)
    {
        return 0;
    }

    // A sound's levelDbfs: a number of dBFS RMS from -120 to -1, or mute (CoenRigs.Trials SoundLevels; task.py SoundLevelDbfs).
    static void Level(List<string> problems, string name, object value)
    {
        double level;
        try { level = SoundLevels.Parse(value); }
        catch (InvalidOperationException e) { problems.Add(name + ": " + e.Message); return; }
        if (!double.IsNaN(level) && !(level >= -120 && level <= -1)) problems.Add(string.Format("{0} ({1}) must be from -120 to -1 dBFS, or {2}", name, level, SoundLevels.Mute));
    }

    // Each task value by its path (TaskSchema.ListFields), a list; none under a null block (penalty.noResponse null).
    static IEnumerable<KeyValuePair<string, System.Collections.IList>> Values(UclOpenCoenDomeNavigationTaskParameters task)
    {
        foreach (var path in TaskSchema.ListFields)
        {
            object at = task;
            foreach (var part in path.Split('.'))
            {
                if (at == null) break;
                at = at.GetType().GetProperty(char.ToUpperInvariant(part[0]) + part.Substring(1)).GetValue(at, null);
            }
            if (at != null || !path.StartsWith("penalty.noResponse.")) yield return new KeyValuePair<string, System.Collections.IList>(path, (System.Collections.IList)at);
        }
    }

    // What one task's values must be (task.py's bounds; Bonsai reads the task file without pydantic), on the task or one
    // combination; an azimuth needs rig.yml's speakers, the reward zone the sweep. x-rules are Python's alone. Every task
    // value is a list of at least one entry (task.py Many), each entry checked alone; the rules between fields hold per
    // combination (one entry each, read [0]), so they run on each combination, and on the task when its values are single.
    static void Check(List<string> problems, UclOpenCoenDomeNavigationTaskParameters task, Sweep sweep, EqualisedSpeakerArray speakers)
    {
        if (task.AuditoryStimulus == null || task.Reward == null || task.TrialStructure == null || task.Optogenetics == null || task.StimulusCutoff == null || task.VisualStimulus == null || task.Penalty == null || task.Track == null || task.Spouts == null || task.Stimulus == null)
        {
            problems.Add("auditoryStimulus, reward, trialStructure, spouts, stimulus, optogenetics, stimulusCutoff, visualStimulus, penalty and track are required");
            return;
        }
        if (task.Penalty.Incorrect == null) { problems.Add("penalty.incorrect must be given"); return; }
        foreach (var kind in new[] { Tuple.Create("penalty.incorrect", task.Penalty.Incorrect), Tuple.Create("penalty.noResponse", task.Penalty.NoResponse) })
        {
            if (kind.Item2 != null && (kind.Item2.Sound == null || kind.Item2.Flash == null)) { problems.Add(kind.Item1 + ".sound and " + kind.Item1 + ".flash must be given"); return; }
        }
        if (task.Reward.Tone == null) { problems.Add("reward.tone must be given"); return; }
        var empty = Values(task).Where(v => v.Value == null || v.Value.Count == 0).Select(v => v.Key).ToList();
        if (empty.Count > 0) { problems.Add(string.Join(", ", empty) + (empty.Count == 1 ? " needs" : " each need") + " at least one entry"); return; }
        var single = Values(task).All(v => v.Value.Count == 1);
        // A NaN or infinite value (YAML's .nan or .inf) would hold the trial start or a penalty timeout for ever, with no error.
        Action<string, IEnumerable<double>, bool> number = (name, values, aboveZero) =>
        {
            if (values.Any(value => !(aboveZero ? value > 0 : value >= 0) || double.IsInfinity(value))) problems.Add(name + (aboveZero ? " must be a finite number above 0" : " must be a finite number, 0 or more"));
        };
        if (task.SyncSquareFlipDivisor < 1) problems.Add("syncSquareFlipDivisor must be a whole number, 1 or more (1 flips the photodiode square at every frame change)");
        var structure = task.TrialStructure;
        var trackBlock = task.Track;
        number("track.lengthCm", trackBlock.LengthCm, true);
        // The quiet waits, the lab's one check each (CoenRigs.Core QuietWait: finite, 0 or more, at most 10 s and 20 cm): a long
        // wait and a licking mouse would hold the trial start with no message.
        foreach (var v in structure.LickQuietSeconds) foreach (var p in QuietWait.LickProblems(v)) problems.Add("trialStructure." + p);
        number("track.wheelGain", trackBlock.WheelGain, true);
        number("track.autoProgressPerSecond", trackBlock.AutoProgressPerSecond, false);
        number("visualStimulus.initialSpatialFrequencyCpd", task.VisualStimulus.InitialSpatialFrequencyCpd, true);
        number("visualStimulus.trackEndSpatialFrequencyCpd", task.VisualStimulus.TrackEndSpatialFrequencyCpd, true);
        number("visualStimulus.initialContrast", task.VisualStimulus.InitialContrast, false);
        var sound = task.AuditoryStimulus;
        foreach (var v in sound.InitialLevelDbfs) Level(problems, "auditoryStimulus.initialLevelDbfs", v);
        // Each penalty kind its own full values (a miss is penalised here, so noResponse must be given: Penalties.Problems); the
        // flashes are checked at Go by PlayPenaltyFlash (PenaltyFlashes).
        problems.AddRange(Penalties.Problems(true, task.Penalty.NoResponse != null));
        foreach (var kind in new[] { Tuple.Create("penalty.incorrect", task.Penalty.Incorrect), Tuple.Create("penalty.noResponse", task.Penalty.NoResponse) }.Where(k => k.Item2 != null))
        {
            number(kind.Item1 + ".timeoutSeconds", kind.Item2.TimeoutSeconds, false);
            foreach (var v in kind.Item2.Sound.LevelDbfs) Level(problems, kind.Item1 + ".sound.levelDbfs", v);
        }
        foreach (var v in task.Reward.Tone.LevelDbfs) Level(problems, "reward.tone.levelDbfs", v);
        if (sound.InitialElevationDeg.Any(e => !(e >= -90 && e <= 90))) problems.Add("auditoryStimulus.initialElevationDeg must each be in [-90, 90]");
        var azimuths = sound.InitialAzimuthDeg.Select(SoundAzimuths.Parse).ToList();
        if (azimuths.Any(a => !(a.HasValue && (double.IsNaN(a.Value) || a.Value >= -180 && a.Value <= 180))))
            problems.Add("auditoryStimulus.initialAzimuthDeg must each be all or a number in [-180, 180]");
        else if (sound.InitialLevelDbfs.Any(l => l as string != SoundLevels.Mute) && (speakers == null || speakers.Speakers == null || speakers.Speakers.Count == 0))
            problems.Add("rig.yml has no speakerArray.speakers to play auditoryStimulus.initialAzimuthDeg on");
        foreach (var v in task.Reward.SizeUl) foreach (var p in TaskBlocks.RewardSizeProblems(v, LoadRewardLine.DefaultMaxRewardUl)) problems.Add("reward." + p);
        foreach (var v in task.AutoRewardProbability) problems.AddRange(TaskBlocks.AutoRewardProblems(v));
        foreach (var v in task.Optogenetics.LaserOnProbability) foreach (var p in TaskBlocks.LaserOnProbabilityProblems(v)) problems.Add("optogenetics." + p);
        foreach (var v in structure.ResponseWindowSeconds) foreach (var p in TaskBlocks.ResponseWindowProblems(v)) problems.Add("trialStructure." + p);
        // The lead's rules (whole 0.05 s steps on the pips' grid, at most 0.2 s, the arm time inside the shortest interval, the
        // trigger no later than the response window's close) are OptoExperiment.Create's, on every combination and device.
        // The response window opens stimulusToResponseWindowSeconds after the first pip (licks before it not counted).
        number("trialStructure.stimulusToResponseWindowSeconds", structure.StimulusToResponseWindowSeconds, false);
        // A negative stimulusToSpoutsInSeconds, the trial's lead, in whole steps (the pips' grid).
        if (task.Spouts.StimulusToSpoutsInSeconds.Any(s => s < 0 && !(Math.Abs(s / TrialRules.StepSeconds - Math.Round(s / TrialRules.StepSeconds)) < 1e-6)))
            problems.Add("spouts.stimulusToSpoutsInSeconds must be a whole number of 0.05 s steps when negative");
        var off = task.StimulusCutoff;
        if (off.TrackFraction.Any(f => !(f > 0 && f <= 1))) problems.Add("stimulusCutoff.trackFraction must each be above 0 and at most 1");
        if (task.WrongLickLimit.Any(n => n < 0)) problems.Add("wrongLickLimit must each be 0 or more");
        // The reward zone lies in the tones the track plays: above its start, at most its top (Sweep.TrackEndHz, 24 kHz).
        if (task.RewardZoneMinHz.Any(hz => !(hz > sweep.StartHz)) || task.RewardZoneMaxHz.Any(hz => !(hz <= sweep.TrackEndHz)))
            problems.Add(string.Format("the reward zone ({0} to {1} Hz) is not inside the track's tones ({2} to {3} Hz)", string.Join(", ", task.RewardZoneMinHz), string.Join(", ", task.RewardZoneMaxHz), sweep.StartHz, sweep.TrackEndHz));
        if (!single)
        {
            // The fields the rules between fields below check too, each entry alone here.
            number("trialStructure.itiMinSeconds", structure.ItiMinSeconds, false);
            number("trialStructure.itiMaxSeconds", structure.ItiMaxSeconds, false);
            foreach (var v in structure.WheelQuietSeconds) foreach (var p in QuietWait.WheelProblems(v, 0)) problems.Add("trialStructure." + p);
            foreach (var v in structure.WheelQuietCm) foreach (var p in QuietWait.WheelProblems(0, v)) problems.Add("trialStructure." + p);
            if (task.Reward.LargeMultiplier.Any(m => !(m > 1) || double.IsInfinity(m))) problems.Add("reward.largeMultiplier must each be above 1");
            if (task.Reward.LargeProbability.Any(m => !(m >= 0 && m <= 1))) problems.Add("reward.largeProbability must each be in [0, 1]");
            return;
        }
        // Between fields, on one combination's values (or a task whose values are single): the lab's blocks by their one C#
        // check each (CoenRigs.Trials TaskBlocks, QuietWait), the spouts and the stimulus off (CoenRigs.Trials Spouts.Problems,
        // StimulusTiming.Problems; task.py's same): a positive stimulusToSpoutsInSeconds at most the response window's opening;
        // the stimulus off before the soonest next one (its soonest outcome the response window's opening, then the shortest
        // penalty timeout, 0 where a reward can come, and itiMinSeconds).
        foreach (var p in TaskBlocks.ItiProblems(structure.ItiMinSeconds[0], structure.ItiMaxSeconds[0])) problems.Add("trialStructure." + p);
        foreach (var p in QuietWait.WheelProblems(structure.WheelQuietSeconds[0], structure.WheelQuietCm[0])) problems.Add("trialStructure." + p);
        foreach (var p in TaskBlocks.LargeRewardProblems(task.Reward.SizeUl[0], task.Reward.LargeMultiplier[0], task.Reward.LargeProbability[0], LoadRewardLine.DefaultMaxRewardUl)) problems.Add("reward." + p);
        var delay = structure.StimulusToResponseWindowSeconds[0];
        var window = structure.ResponseWindowSeconds[0];
        var spouts = task.Spouts;
        problems.AddRange(Spouts.Problems(spouts.StimulusToSpoutsInSeconds[0], spouts.AlwaysIn[0], spouts.RewardConsumptionSeconds[0], structure.ItiMinSeconds[0], delay));
        problems.AddRange(StimulusTiming.Problems(task.Stimulus.DurationSeconds[0], task.Stimulus.ResponseToStimulusOffSeconds[0], structure.ItiMinSeconds[0], window.HasValue ? delay + window.Value : double.PositiveInfinity, delay, MinOutcomeToItiSeconds(task)));
        if (!(task.RewardZoneMinHz[0] < task.RewardZoneMaxHz[0])) problems.Add(string.Format("the reward zone ({0} to {1} Hz) is not inside the track's tones ({2} to {3} Hz)", task.RewardZoneMinHz[0], task.RewardZoneMaxHz[0], sweep.StartHz, sweep.TrackEndHz));
        // The device, power, conditions file and the laser's cap (a response window with a device) are OptoExperiment.Create's.
    }

    public Trial Next()
    {
        var t = new Trial();
        t.trialNumber = ++drawn;
        // The condition, then one of its combinations (every list pick), whose values the trial draws from.
        t.trialConditionId = WeightedCondition();
        var condition = conditions[t.trialConditionId];
        t.trialType = condition.TrialType;
        var combination = condition.Combinations[condition.Combinations.Count == 1 ? 0 : random.Next(condition.Combinations.Count)];
        t.trialCombinationId = combination.Id;
        var p = t.values = combination.Task;
        var structure = p.TrialStructure;
        t.itiSeconds = structure.ItiMinSeconds[0] + (structure.ItiMaxSeconds[0] - structure.ItiMinSeconds[0]) * random.NextDouble();  // trial 1 too, from the first clock tick, so Zapit is armed before its trigger
        t.trackLengthWheelCm = p.Track.LengthCm[0] / p.Track.WheelGain[0];  // wheel cm to the end
        // A cutoff trial's combination says which stimuli switch off and at which fraction. A fraction of 1 is the
        // track's end, where the trial ends (or, on auto-reward, its last pip plays): never, so the trial is an ordinary one.
        var stimuli = p.StimulusCutoff.Stimulus[0];
        var off = stimuli != CutoffStimulus.None && p.StimulusCutoff.TrackFraction[0] < 1;
        t.cutoffFraction = off ? p.StimulusCutoff.TrackFraction[0] : double.NaN;
        t.auditoryCutoff = stimuli == CutoffStimulus.Auditory || stimuli == CutoffStimulus.Both;
        t.visualCutoff = stimuli == CutoffStimulus.Visual || stimuli == CutoffStimulus.Both;
        t.autoReward = random.NextDouble() < p.AutoRewardProbability[0];   // so 1 is every trial and 0 none
        t.visualInitialContrast = p.VisualStimulus.InitialContrast[0];
        t.auditoryInitialLevelDbfs = SoundLevels.Parse(p.AuditoryStimulus.InitialLevelDbfs[0]);
        var sounding = !double.IsNaN(t.auditoryInitialLevelDbfs);
        // Where the pips play: every speaker ("all"), or rig.yml's speaker nearest the picked azimuth at initialElevationDeg; nowhere when mute.
        var azimuth = SoundAzimuths.Parse(p.AuditoryStimulus.InitialAzimuthDeg[0]).Value;
        t.speakerChannel = sounding ? SoundAzimuths.AllSpeakersChannel : -1;
        t.auditoryInitialAzimuthDeg = double.NaN;
        t.auditoryInitialElevationDeg = double.NaN;
        if (sounding && !double.IsNaN(azimuth))
        {
            var speaker = SoundAzimuths.NearestSpeaker(speakers, azimuth, p.AuditoryStimulus.InitialElevationDeg[0]).Value;
            t.speakerChannel = speaker.Channel;
            t.auditoryInitialAzimuthDeg = speaker.Position.Azimuth;
            t.auditoryInitialElevationDeg = speaker.Position.Elevation;
        }
        // With a device every trial is sent a condition, laser-off trials at 0 mW (Pip, decision 11); with none the stream is untouched.
        Opto.Draw(random, t.trialNumber, p.Optogenetics, out t.laserCondition, out t.laserPointsMm, out t.laserOn, out t.laserPowerMw);
        // The reward: a large one with the combination's largeProbability.
        var large = random.NextDouble() < p.Reward.LargeProbability[0];
        t.rewardOfferedUl = large ? p.Reward.SizeUl[0] * p.Reward.LargeMultiplier[0] : p.Reward.SizeUl[0];
        t.DrawVisualPhase(random);
        return t;
    }

    /// <summary>A trial condition drawn with the weights as relative chances (TrialRules.Create refuses all 0).</summary>
    int WeightedCondition()
    {
        int draw = random.Next(conditions.Sum(c => c.Weight));
        for (int i = 0; i < conditions.Count; i++)
        {
            draw -= conditions[i].Weight;
            if (draw < 0) return i;
        }
        throw new InvalidOperationException("No trial condition drawn.");
    }
}

[Combinator]
[Description("Reads the task file's text into the task (CoenRigs.Core TaskYaml.Read): as DeserializeFromYaml, but a trial condition's set values keep their YAML types (numbers, bools), so Settings_Task logs them as such.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ReadTask
{
    public IObservable<UclOpenCoenDomeNavigationTaskLogic> Process(IObservable<string> source)
    {
        return source.Select(TaskYaml.Read<UclOpenCoenDomeNavigationTaskLogic>);
    }
}

[Combinator]
[Description("Checks the task at Go and makes the rules the trials are drawn from and run by. Inputs: (the task file's text, TaskText; rig.yml; sweep), Zapit's bank (Zapit.Bank) and ZapitRig (a value when ZapitDaq opened at launch); the task is read as ReadTask reads it and its conditions built over the text as written; rig.yml's speakerArray places initialAzimuthDeg's nearest speaker. Stops the workflow on a task whose curriculum is empty or malformed, a trial condition that cannot be built (its set and pairs over the task's values, every combination), a reward zone outside the track's tones or the optogenetics rules (CoenRigs.Opto OptoExperiment: the device against the rig and what opened at launch, the lead, the outcome cap, the bank, the laser limit and the ZapitTrigger pulse width, at most 65535 ms).")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class CheckTaskAtGo
{
    public IObservable<TrialRules> Process(IObservable<Tuple<string, LabRig, Sweep>> source, IObservable<ZapitBank> bank, IObservable<CoenRigs.Rigs.ZapitRig> zapitRig)
    {
        // The bank as loaded at Go, null when none was (a rig without Zapit-Bonsai never loads one). Zapit.Bank is a
        // BehaviorSubject, subscribed first, so its last bank is in hand before the task text comes, once. ZapitRig is an
        // AsyncSubject settled at launch: a value when ZapitDaq opened, none when it stayed closed.
        var opened = zapitRig.Select(_ => true).Concat(Observable.Return(false)).Take(1);
        return bank.StartWith((ZapitBank)null).CombineLatest(source, (loaded, input) => Tuple.Create(input, loaded)).Take(1)
            .Zip(opened, (x, daq) => TrialRules.Create(x.Item1.Item1, x.Item1.Item3, x.Item1.Item2, x.Item2, daq));
    }
}

[Combinator]
[Description("Runs the trials (lib-coen-rigs TrialLoop) by the task's rules on the experiment's opto device (CoenRigs.Opto ZapitOpto, on ZapitDaq's events). Inputs: the rules, the Harp clock in seconds, the wheel in cm, the left and right lick states, ZapitDaq's events (Zapit.Events). The right spout is not the task's answer, but a lick on it holds the trial start, as the left's does.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class RunTrials
{
    public IObservable<TrialEvent<Trial, StimulusFrame, TrialOutcome>> Process(IObservable<TrialRules> rules, IObservable<double> clock,
        IObservable<double> wheelCm, IObservable<bool> lickLeft, IObservable<bool> lickRight, IObservable<ZapitDaqEvent> zapitEvents)
    {
        return ZapitOpto.Observe<Trial, StimulusFrame, TrialOutcome>(rules, clock, new[] { lickLeft, lickRight }, zapitEvents, wheelCm);
    }
}
