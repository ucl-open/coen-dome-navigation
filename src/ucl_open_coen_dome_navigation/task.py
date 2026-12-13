"""The task file's schema: config/task-abstract-corridor.yml, which app-rig-control copies at launch and again at Go with the
form's edits; the workflow reads the copy (TaskPath) at Go. Ported from Tom Childs' auditory-vr-corridor task.py.

The stage is a stage of the lab's Mouse Curriculum, recorded only as the task file's curriculum
(K:\\config\\curricula\\coen-dome-navigation\\task-abstract-corridor.conditions.yml): app-rig-control writes that stage's values
over this file's flat values at launch and fills curriculum (id, code, version, path, label, sha256); trialStructure holds the
timing, track the track, reward the reward and its tone, penalty each penalised kind's timeout, sound
and flash, and rngSeed seeds every draw. The sweep is src/sounds/sweep.json's,
made with the tone files (`uv run generate-waveforms`), not the task file's. Every sound plays at a level in dBFS RMS
(auditoryStimulus, reward.tone and each penalty kind's sound), each a condition-level value; the background noise is the lab's, at its
level in rig.yml (speakerArray.backgroundNoiseLevelDbfs). The pips are stored at sweep.json's pipLevelDbfs.

What a trial shows and offers is its trial condition's combination: a condition may set any field but the experiment fields
(x-experiment-fields, EXPERIMENT_FIELDS). Every other value is a list of at least one entry (LIST_FIELDS, coen_rigs.core.task
Many), named in the singular, and expands into its combinations, one entry each; the draw reads every value per trial from the
trial's combination (its row of Settings_Combinations the trialCombinationId column). Its trialType, derived from its values
(TRIAL_TYPES), names it and drives nothing."""

import json
import math
from enum import StrEnum
from pathlib import Path
from typing import Annotated, Literal

# Integers are int: coen_rigs' Int carries its own range, which drops a Field's ge or gt.
from coen_rigs.core.base import Bool, Double, String
from coen_rigs.core.task import (
    MAX_REWARD_UL,
    Iti,
    LickQuietWait,
    Many,
    Penalty,
    ResponseWindow,
    SoundLevelDbfs,
    Spouts,
    StimulusTiming,
    Task,
    TaskBlock,
    TaskParameters,
    WheelQuietWait,
    level_dbfs,
    single,
)
from coen_rigs.core.task import (
    Reward as LabReward,
)
from coen_rigs.trials import conditioned_task as ct
from coen_rigs.trials.conditioned_task import ALL_SPEAKERS, SoundAzimuth
from coen_rigs.opto import LaserEndMode, Optogenetics
from pydantic import ConfigDict, Field, model_validator

from ucl_open_coen_dome_navigation import __semver__

STEP_SECONDS = 0.05  # the tone pips are 50 ms apart on the Harp clock (TrialLogic.cs StepSeconds)

SWEEP_FILE = Path(__file__).resolve().parents[1] / "sounds" / "sweep.json"  # src/sounds/sweep.json


def sweep() -> dict:
    """The sweep the committed tone files were made for: startHz, endHz, pipCount, pipLevelDbfs and the waveforms' sampleRate."""
    return json.loads(SWEEP_FILE.read_text(encoding="utf-8"))


def track_end_hz(made: dict) -> float:
    """The highest tone the track plays: startHz times endHz / startHz in whole numbers (Sweep.cs TrackEndHz, 24 kHz)."""
    return made["startHz"] * math.floor(made["endHz"] / made["startHz"])


def min_outcome_to_iti(task: dict) -> float:
    """The shortest outcome to next interval a trial of this task (by alias, as JSON) can have: the shortest penalty timeout
    among the outcomes that can occur, 0 where a reward can come. Every trial here can be rewarded (a lick in the zone, or
    auto-reward), so 0 (TrialLogic.cs MinOutcomeToItiSeconds)."""
    return 0.0


class TrialStructure(Iti, ResponseWindow, LickQuietWait, WheelQuietWait):
    """Timing of each trial. The inter-trial interval (coen_rigs.core.task Iti) runs to this trial's first tone pip, with a
    quiet mouse, from the last trial's outcome when rewarded (outcome, interval; the spouts out spouts.rewardConsumptionSeconds into it)
    or its outcome plus its penalty timeout when penalised (outcome, timeout, interval); trial 1: from the first clock tick after Go. The response window opens stimulusToResponseWindowSeconds
    after the first tone pip, licks before it not counted, and runs responseWindowSeconds from there; null: it never closes
    (optogenetics then refused, as the laser's cap is derived from it). The quiet waits count from the interval's start
    (coen_rigs.core.task LickQuietWait, WheelQuietWait)."""

    stimulus_to_response_window_seconds: Many[Annotated[Double, Field(ge=0)]] = Field(
        default=[0.0],
        description="From stimulus onset (the first tone pip) to the response window opening, in seconds; responseWindowSeconds runs from that opening, and licks before it are not counted",
    )


class Track(TaskBlock):
    """The virtual track: its length, how far it moves per wheel cm and how fast it moves on its own."""

    length_cm: Many[Annotated[Double, Field(gt=0)]] = Field(
        default=[80.0, 100.0, 120.0], description="Track length, in track cm (the mouse runs track cm / wheelGain of wheel)"
    )
    wheel_gain: Many[Annotated[Double, Field(gt=0)]] = Field(default=[8.0], description="Track cm per wheel cm: the track's tone and grating move this many cm for each cm the wheel turns, so the mouse runs track length / wheelGain cm of wheel to the end")
    auto_progress_per_second: Many[Annotated[Double, Field(ge=0)]] = Field(
        default=[0.04],
        description="Fraction of the track the tone and grating advance per second on their own from the trial start, added to what the wheel sets; 0: none. Moves the stimulus only: the track's end and the cutoff points are judged on the wheel alone",
    )


class VisualStimulus(TaskBlock):
    """The grating: its initial contrast, and its spatial frequency from the initial one at the track's start to the one at
    its end on a log scale, as the tone does (TrialLogic.cs TrialRules.Frame)."""

    initial_contrast: Many[Annotated[Double, Field(ge=0)]] = Field(
        default=[1.0], description="The grating's contrast as the trial starts (BonVision's Contrast, 1 full contrast); 0 shows no grating"
    )
    initial_spatial_frequency_cpd: Many[Annotated[Double, Field(gt=0)]] = Field(default=[0.03], description="The grating's spatial frequency at the track's start, in cycles per degree")
    track_end_spatial_frequency_cpd: Many[Annotated[Double, Field(gt=0)]] = Field(default=[0.3], description="The grating's spatial frequency at the track's end, in cycles per degree")


class AuditoryStimulus(ct.AuditoryStimulus):
    """The tone sweep's pips (src/sounds/pips.bin), each equalised for its speaker: on every rig.yml speaker where the
    picked initial azimuth is "all", else on rig.yml's speaker nearest it at initialElevationDeg."""

    initial_level_dbfs: Many[SoundLevelDbfs] = level_dbfs(-45.0, "The tone sweep's pips")
    initial_azimuth_deg: Many[SoundAzimuth] = Field(
        default=[ALL_SPEAKERS],
        description=(
            "Where the pips play: \"all\" on every rig.yml speaker at once (the corridor's sound, logged "
            "auditoryInitialAzimuthDeg NaN with a level); a signed azimuth in degrees (positive right, 0 the centre) on rig.yml's "
            "speaker nearest it at initialElevationDeg, logged as that speaker's auditoryInitialAzimuthDeg and auditoryInitialElevationDeg. Unused where the level is mute"
        ),
    )


class StimulusCutoff(TaskBlock):
    """A cutoff trial: which stimuli switch off, and where (a condition sets stimulus to make its trials cutoff ones).

    Each stimulus it names switches off once the mouse has run trackFraction of the trial's track; the other stays on. Everything else about the trial is unchanged, so it is still
    rewarded as normal: the animal has to keep going and find the reward zone without the stimulus.
    """

    # Its generated enum is Stimulus2 (Bonsai.Sgen names an entry enum after the field, Stimulus taken): TrialLogic.cs CutoffStimulus.
    stimulus: Many[Literal["none", "auditory", "visual", "both"]] = Field(
        default=["none"],
        description="The stimuli that switch off: none (an ordinary trial), auditory (the tone), visual (the grating) or both",
    )
    track_fraction: Many[Annotated[Double, Field(gt=0, le=1)]] = Field(
        default=[1.0],
        description=(
            "Where the stimuli switch off, as a fraction of the trial's track length, above 0 and at most 1; 1 (the default) is the "
            "track's end, so never during the trial: a cutoff condition sets its own fraction"
        ),
    )


class SpoutsSettings(Spouts):
    """The spouts (the lab's block, coen_rigs.core.task Spouts; CoenRigs.Trials SpoutCommands): only the left spout counts.
    Always in (this task's default): both spouts stay where Ready put them all experiment, as before the block. Otherwise the left
    spout alone comes in at the SpoutsIn cue, stimulusToSpoutsInSeconds from the first pip (negative: before it, the trial
    starting that much earlier; always in, no lead), stays in on a reward and goes out without one, and goes out
    rewardConsumptionSeconds into the next interval (time to drink a reward, inside the interval; nothing while always in). A lick counts from the response window's opening (trialStructure.stimulusToResponseWindowSeconds after
    the first pip), so a positive stimulusToSpoutsInSeconds is at most that (lib's Spouts.check_fits); a negative one, the
    trial's lead, is in whole 50 ms steps (the pips' grid from the trial start)."""

    always_in: Many[Bool] = Field(
        default=[True], description="Always in: both spouts stay where Ready put them for the whole experiment, never moved by the task (this task's default)"
    )

    @model_validator(mode="after")
    def _the_lead_on_the_pip_grid(self):
        for lead in self.stimulus_to_spouts_in_seconds:
            steps = lead / STEP_SECONDS
            if lead < 0 and abs(steps - round(steps)) > 1e-6:
                raise ValueError(f"spouts.stimulus_to_spouts_in_seconds ({lead}) must be a multiple of the {STEP_SECONDS} s step interval")
        return self


class Stimulus(StimulusTiming):
    """When the tone and grating end (the lab's block, coen_rigs.core.task StimulusTiming): durationSeconds from the first pip,
    or responseToStimulusOffSeconds after the outcome (on a miss, the response window's end or the track's end), whichever comes
    first; until then they go on following the wheel and the auto-progress after the outcome, held at the track's end. A cutoff
    trial's cut stimuli stay off. Logged as stimulusOffTime (the earlier of this and a cutoff where neither stimulus plays)."""

    response_to_stimulus_off_seconds: Many[Annotated[Double, Field(ge=0)] | None] = Field(
        default=[0.0],
        description="From the response (the outcome; on a miss, the response window's end or the track's end) to the stimulus off, in seconds, unless the duration ends it first: 0 (the default), off at the outcome; null, the outcome does not end it (it runs durationSeconds); at most the shortest penalty timeout (0 where a reward can come, so every trial here) plus itiMinSeconds",
    )


class OptoDevice(StrEnum):
    """The opto system that runs an experiment's trials, or none: none; zapitBonsai, ZapitDaq on this rig's NI card;
    zapitMatlab, record label: MATLAB Zapit ran this (retired 2026); cannot be launched."""

    NONE = "none"
    ZAPIT_BONSAI = "zapitBonsai"
    # Kept so the experiments MATLAB Zapit ran still validate and load; the lib refuses it at launch and at Go.
    ZAPIT_MATLAB = "zapitMatlab"


class OptogeneticsSettings(Optogenetics):
    """Optogenetics (the lab's block, coen_rigs.opto Optogenetics): device none or zapitBonsai (zapitMatlab a record label
    only, OptoDevice), and the laser until the outcome only (LASER_ENDS). The laser starts at the trigger, laserToStimulusSeconds before the first tone
    pip (stimulus onset; after it if negative), and stops at the trial's outcome, or at a cap derived at Go (the longest
    stimulusToResponseWindowSeconds plus responseWindowSeconds plus laserToStimulusSeconds any weighted condition can draw, plus
    0.25 s), so a device needs a response window in every condition. The lead, ramp-down and laser-limit rules are the lib's
    (CoenRigs.Opto OptoExperiment, coen_rigs.opto optogenetics_problems)."""

    LASER_ENDS = (LaserEndMode.OUTCOME,)

    device: OptoDevice = Field(
        default=OptoDevice.NONE,
        description="The opto system: none; zapitBonsai, ZapitDaq on this rig's NI card (rig.yml's Zapit-Bonsai fields), opened at launch only when the task file then says zapitBonsai; zapitMatlab, a record label only (OptoDevice)",
    )
    laser_end: LaserEndMode = Field(
        default=LaserEndMode.OUTCOME,
        description="When the laser and the masking light end: outcome, at the trial's outcome, at most the longest trigger to response window's close plus 0.25 s, derived at Go (this task's only end)",
    )


# The experiment fields (the schema's x-experiment-fields; TaskSchema.ExperimentFields, generated): what cannot change per trial, so
# a condition may not set it (the path or any path under it). A condition may set every other field: the draw reads it per
# trial from the trial's combination. A condition's blank takes the stage's, then the task's value.
_COMMON = ct.COMMON_EXPERIMENT_FIELDS
# The lab's (ct.COMMON_EXPERIMENT_FIELDS) and the photodiode square's flip divisor; every sound's level is condition-level.
EXPERIMENT_FIELDS = {
    **_COMMON,
    "syncSquareFlipDivisor": "the photodiode square counts frame changes one way for the whole experiment, so its flips match WorkflowData_SyncSquare's frames",
}


# Where one setting limits another (the schema's x-rules, JSON Schema over dotted paths; coen_rigs.core.conditions
# evaluates them), as coen-dome-decision-making's. No corridor setting limits another, so its rules only say what goes unread.
RULES = (
    {"if": ct.if_({"visualStimulus.initialContrast": {"items": {"const": 0}}}), "unused": ["visualStimulus.initialSpatialFrequencyCpd", "visualStimulus.trackEndSpatialFrequencyCpd"],
     "message": "visualStimulus.initialContrast 0 shows no grating, so its spatial frequencies are unread"},
    {"if": ct.if_({"auditoryStimulus.initialLevelDbfs": {"items": {"const": "mute"}}}), "unused": ["auditoryStimulus.initialAzimuthDeg", "auditoryStimulus.initialElevationDeg"],
     "message": "auditoryStimulus.initialLevelDbfs mute plays no tone, so where it plays is unread"},
    {"if": ct.if_({"autoRewardProbability": {"items": {"const": 1}}}), "unused": ["wrongLickLimit", "rewardZoneMaxHz"],
     "message": "autoRewardProbability 1 rewards every trial, so the lick limits are unread"},
    {"if": ct.if_({"stimulusCutoff.stimulus": {"items": {"const": "none"}}}), "unused": ["stimulusCutoff.trackFraction"],
     "message": "stimulusCutoff.stimulus none switches nothing off, so its track fraction is unread"},
)
# How a condition is named (the schema's x-trial-types; derive_trial_type, the C#'s TrialTypes.Derive at Go), logged as
# trialType: it names rows and analysis groups and drives nothing. coen-dome-decision-making's words without its targets or
# azimuths (so no audiovisualConflict: the corridor has no side for the stimuli to disagree on): first match wins, on the
# condition's values each as a list. The grating shown (a contrast above 0) and the tone heard (a level, not mute): both
# audiovisualCoherent, one alone visual or auditory, neither neutral. A condition whose stimulusCutoff.stimulus is not none
# (a stimulus switches off) takes "Truncated" after its name, first: neutral has no stimulus, so no truncated form.
_OFF = {"stimulusCutoff.stimulus": {"contains": {"enum": ["auditory", "visual", "both"]}}}
TRIAL_TYPES = (
    {"trialType": "audiovisualCoherentTruncated", "if": ct.if_({"visualStimulus.initialContrast": ct.ABOVE_0, "auditoryStimulus.initialLevelDbfs": ct.SOUNDING, **_OFF})},
    {"trialType": "audiovisualCoherent", "if": ct.if_({"visualStimulus.initialContrast": ct.ABOVE_0, "auditoryStimulus.initialLevelDbfs": ct.SOUNDING})},
    {"trialType": "visualTruncated", "if": ct.if_({"visualStimulus.initialContrast": ct.ABOVE_0, **_OFF})},
    {"trialType": "visual", "if": ct.if_({"visualStimulus.initialContrast": ct.ABOVE_0})},
    {"trialType": "auditoryTruncated", "if": ct.if_({"auditoryStimulus.initialLevelDbfs": ct.SOUNDING, **_OFF})},
    {"trialType": "auditory", "if": ct.if_({"auditoryStimulus.initialLevelDbfs": ct.SOUNDING})},
    {"trialType": "neutral"},
)
# What some weighted condition must draw (the schema's x-required-conditions; coen_rigs.core.conditions.required_problems):
# nothing, as the corridor has no target.
REQUIRED_CONDITIONS = ()


class TrialCondition(ct.TrialCondition):
    """One kind of trial in the mix (coen-dome-decision-making's shape): its relative weight, its condition-level values (set)
    by dotted path and the lists it pairs; its trialType is derived from its initial contrast and level (TRIAL_TYPES), never stored.
    Every task value is a list (LIST_FIELDS), one entry picked per trial; a set gives a list ([value] for one). Paired lists
    share one picked index per trial."""

    pairs: list[list[String]] = Field(
        default_factory=list,
        description="Groups of paths whose lists (the set's, else the task's) have equal length and share one picked index per trial; unpaired lists are picked independently",
    )


class Curriculum(ct.Curriculum):
    """The Mouse Curriculum stage the values came from, and the task file's only record of the stage: filled by app-rig-control
    at launch; empty in the repo's task files. Bonsai only records it."""

    label: String = Field(description="The stage's label in the curriculum")
    sha256: String = Field(description="The sha256 of the curriculum file's text app-rig-control ran it from")


class Reward(LabReward):
    """Reward delivery on the left spout's valve (the lab's reward block): the size, the large-reward trials and the reward
    tone (src/sounds/reward_tone.bin, CoenRigs.Blocks PlayRewardTone) at tone.levelDbfs, on every speaker."""


class UclOpenCoenDomeNavigationTaskParameters(TaskParameters, ct.ConditionedTask):
    """Task parameters for the coen-dome-navigation corridor: the lab's blocks in the lab's order (the mix, timing, stimuli,
    reward, penalty, optogenetics), then the spouts, the stimulus's end, the track, the reward zone, the wrong-lick limit and stimulus cutoff.

    A lick first counts from the response window's opening, trialStructure.stimulusToResponseWindowSeconds after the trial's first tone pip. Auto-reward is given on the pip whose tone reaches the reward zone's floor (rewardZoneMinHz), no lick needed, and the trial's licks are ignored (outcomeReason rewardZoneReached); on the other trials only a lick in the zone is rewarded. A trial that runs out of time or track with the tone in the zone, or ends outside the zone, is penalised. The reward is given on the left spout's valve, planned from the valve's calibration (calibration\\RewardValve-Left.json); an uncalibrated valve stops the workflow at Start."""

    model_config = ConfigDict(json_schema_extra=ct.schema_extra(EXPERIMENT_FIELDS, RULES, TRIAL_TYPES, REQUIRED_CONDITIONS))
    EXPERIMENT_FIELDS = EXPERIMENT_FIELDS
    RULES = RULES
    TRIAL_TYPES = TRIAL_TYPES
    REQUIRED_CONDITIONS = REQUIRED_CONDITIONS

    curriculum: Curriculum | None = Field(
        default=None,
        description="The Mouse Curriculum stage these values came from, the only record of the stage, filled by app-rig-control at launch; Go refuses a task whose curriculum is empty or malformed",
    )
    trial_conditions: list[TrialCondition] = Field(
        min_length=1,
        description=(
            "The trial mix: each new trial picks one condition at random with the weights as relative chances, independently of every other "
            "trial, then one of its combinations: the task's values with the condition's set over them, any field but x-experiment-fields', each list field one entry; "
            "its trialType, derived from its values (x-trial-types), is the trial row's. One whole value: a curriculum stage's conditions replace it; the trialConditionId column is its 0-based index"
        ),
        json_schema_extra={"x-whole": True},
    )
    trial_structure: TrialStructure = Field(description="Timing of each trial")
    visual_stimulus: VisualStimulus = Field(description="The grating: its initial contrast and spatial frequencies along the track")
    auditory_stimulus: AuditoryStimulus = Field(description="The tone sweep's pips (src/sounds/pips.bin), each played at initialLevelDbfs")
    reward: Reward = Field(description="Reward delivery parameters")
    auto_reward_probability: Many[Annotated[Double, Field(ge=0, le=1)]] = Field(
        default=[1.0], description="Probability that a trial is an auto-reward trial, rewarded on reaching the zone's floor without a lick; 0: never, 1: every trial"
    )
    penalty: Penalty = Field(
        description="What a penalised trial costs by its kind (coen_rigs.core.task Penalty): incorrect, a trial ending outside the zone; noResponse, one out of time or track (a miss), which this task penalises, so never null"
    )
    optogenetics: OptogeneticsSettings = Field(description="Optogenetics: the device (none or zapitBonsai) and the laser until the outcome")
    spouts: SpoutsSettings = Field(
        default=SpoutsSettings(stimulus_to_spouts_in_seconds=[0.0]), description="When the spouts move: always in, or the left spout in before the first pip and out after the reward"
    )
    stimulus: Stimulus = Field(default=Stimulus(), description="When the tone and grating end: at the outcome, after it, or after a duration")
    track: Track = Field(default=Track(), description="The virtual track")
    reward_zone_min_hz: Many[Annotated[Double, Field(ge=1)]] = Field(default=[18000], description="Lower frequency of the reward zone, in Hz, above the sweep's start (src/sounds/sweep.json)")
    reward_zone_max_hz: Many[Annotated[Double, Field(ge=1)]] = Field(default=[24000], description="Upper frequency of the reward zone, in Hz, at most the track's top (24 kHz: the sweep's start times endHz / startHz in whole numbers, src/sounds/sweep.json)")
    wrong_lick_limit: Many[Annotated[int, Field(ge=0)]] = Field(default=[0], description="Licks outside the zone that end the trial; 0: wrong licks never end it")
    stimulus_cutoff: StimulusCutoff = Field(default=StimulusCutoff(), description="Which stimuli switch off part way along the track, and where")
    sync_square_flip_divisor: Annotated[int, Field(ge=1)] = Field(
        default=1,
        description=(
            "The photodiode square (azimuth +130 and -130, elevation -22.5, under the sensor on either side of the dome) flips "
            "black and white on every this-many changes of the rendered corridor frame (each logged in WorkflowData_SyncSquare): "
            "1, every change; 2, every other. The sensor on the Behavior board's DIPort0 sees the projector only in bursts on its "
            "120 Hz cycle, so flips faster than about 60 a second (two in one cycle) may be lost; 2 halves the rate"
        ),
    )

    # The rules between fields hold per combination (each list field one entry), so they run on each combination
    # (ct.ConditionedTask._conditions_run validates every one), and on the task file when its values are single.
    @model_validator(mode="after")
    def _zone_ordered(self):
        if single(self.reward_zone_min_hz, self.reward_zone_max_hz) and self.reward_zone_min_hz[0] >= self.reward_zone_max_hz[0]:
            raise ValueError("reward_zone_min_hz must be below reward_zone_max_hz")
        return self

    @model_validator(mode="after")
    def _large_reward_fits(self):
        reward = self.reward
        if not single(reward.size_ul, reward.large_multiplier, reward.large_probability):
            return self
        size, multiplier = reward.size_ul[0], reward.large_multiplier[0]
        if reward.large_probability[0] > 0 and size * multiplier > MAX_REWARD_UL + 1e-9:
            raise ValueError(
                f"reward.size_ul ({size} ul) x reward.large_multiplier ({multiplier}) is more than {MAX_REWARD_UL} ul, the most one reward may ask for"
            )
        return self

    @model_validator(mode="after")
    def _spouts_and_stimulus_fit(self):
        # TrialLogic.cs TrialDraw.Check's same rules (CoenRigs.Trials Spouts.Problems, StimulusTiming.Problems and
        # Penalties.Problems): a lick counts from the response window's opening, the soonest outcome; a miss is penalised.
        s, spouts, stimulus = self.trial_structure, self.spouts, self.stimulus
        self.penalty.check_misses(True)
        if not single(s.iti_min_seconds, s.stimulus_to_response_window_seconds, s.response_window_seconds, spouts.always_in, spouts.stimulus_to_spouts_in_seconds,
                      spouts.reward_consumption_seconds, stimulus.duration_seconds, stimulus.response_to_stimulus_off_seconds):
            return self
        iti, delay, window = s.iti_min_seconds[0], s.stimulus_to_response_window_seconds[0], s.response_window_seconds[0]
        spouts.check_fits(iti, delay)
        stimulus.check_fits(
            iti, math.inf if window is None else delay + window,
            stimulus_to_earliest_outcome_seconds=delay, min_outcome_to_iti_seconds=min_outcome_to_iti(self.model_dump(by_alias=True)),
        )
        return self

    @classmethod
    def between_trials(cls, tasks: list[dict], context: dict | None = None) -> None:
        """TrialLogic.cs TrialDraw.CheckTask's rules across the weighted combinations (CoenRigs.Trials StimulusTiming
        BetweenTrialsProblems): each stimulus off before the soonest next stimulus, its durationSeconds past its soonest outcome
        (stimulusToResponseWindowSeconds) and the longest responseToStimulusOffSeconds each within the shortest outcome to next
        interval (min_outcome_to_iti over every combination) plus the shortest itiMinSeconds; and (CoenRigs.Trials Spouts
        BetweenTrialsProblems) the longest spouts.rewardConsumptionSeconds plus the spouts' longest lead before the first pip
        (a negative stimulusToSpoutsInSeconds where the spouts are not always in) at most the shortest itiMinSeconds. Each
        combination's list fields hold its one entry."""
        if not tasks:
            return
        iti = min(t["trialStructure"]["itiMinSeconds"][0] for t in tasks)
        consumption = max(t["spouts"]["rewardConsumptionSeconds"][0] for t in tasks)
        lead = max([0.0] + [-t["spouts"]["stimulusToSpoutsInSeconds"][0] for t in tasks if not t["spouts"]["alwaysIn"][0]])
        if consumption + lead > iti + 1e-9:
            raise ValueError(f"spouts.rewardConsumptionSeconds {consumption} s plus the spouts' longest lead before the stimulus {lead:g} s exceeds itiMinSeconds {iti} s of a combination that may come next")
        gap = min(min_outcome_to_iti(t) for t in tasks) + iti
        past = [t["stimulus"]["durationSeconds"][0] - t["trialStructure"]["stimulusToResponseWindowSeconds"][0] for t in tasks if t["stimulus"]["durationSeconds"][0] is not None]
        if past and max(past) > gap + 1e-9:
            raise ValueError(f"stimulus.durationSeconds runs {max(past):g} s past the soonest outcome, longer than the shortest outcome to next interval plus itiMinSeconds ({gap:g} s) of a combination that may come next")
        after = [t["stimulus"]["responseToStimulusOffSeconds"][0] for t in tasks if t["stimulus"]["responseToStimulusOffSeconds"][0] is not None]
        if after and max(after) > gap + 1e-9:
            raise ValueError(f"stimulus.responseToStimulusOffSeconds {max(after)} s exceeds the shortest outcome to next interval plus itiMinSeconds ({gap:g} s) of a combination that may come next")

    @model_validator(mode="after")
    def _zones_inside_the_track(self):
        made = sweep()
        top = track_end_hz(made)
        if any(hz <= made["startHz"] for hz in self.reward_zone_min_hz) or any(hz > top for hz in self.reward_zone_max_hz):
            raise ValueError(f"the reward zone is not inside the track's tones ({made['startHz']} to {top:g} Hz, src/sounds/sweep.json)")
        return self


# The list fields, every task value but the experiment fields, one entry of which each trial draws (coen_rigs.core.conditions.pick_lists).
LIST_FIELDS = UclOpenCoenDomeNavigationTaskParameters.list_fields()


class UclOpenCoenDomeNavigationTaskLogic(Task):
    """Task logic definition for the coen-dome-navigation experiment."""

    version: Literal[__semver__] = __semver__
    name: Literal["UclOpenCoenDomeNavigation"] = Field(default="UclOpenCoenDomeNavigation", description="Name of the task logic", frozen=True)
    task_parameters: UclOpenCoenDomeNavigationTaskParameters = Field(description="Parameters of the task logic")
