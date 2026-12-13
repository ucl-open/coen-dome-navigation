"""schemas/trial-columns.yml starts with the lab's shared block, its core with the optogenetics and quietWait blocks (coen_rigs.trials.trials):
the same names, order, types, units and descriptions in every dome task, so one analysis reads them all."""

import re
from pathlib import Path

import pytest
import yaml
from coen_rigs.trials.trials import shared_block_problems


def test_the_trial_columns_start_with_the_shared_block():
    columns = yaml.safe_load((Path(__file__).parents[1] / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))
    assert shared_block_problems(columns, ("quietWait", "optogenetics", "conditions", "stimulus", "autoReward")) == []
    # The columns the shared blocks replaced are gone, and trial columns are camelCase outcomes.
    gone = {"penaltySoundOn", "wheelGain", "autoRewarded", "trialCondition", "auditoryAmplitude", "auditoryAzimuthDeg"}
    assert not gone & set(columns)
    assert columns["outcome"]["values"] == ["correct", "incorrect", "noResponse", "auto"]

def test_every_outcome_reason_the_rules_write_is_listed():
    # The outcomeReason values trial-columns.yml lists are the ones TrialLogic.cs writes.
    root = Path(__file__).parents[1]
    listed = yaml.safe_load((root / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))["outcomeReason"]["values"]
    code = (root / "src" / "TaskLogic" / "TrialLogic.cs").read_text(encoding="utf-8")
    written = set(re.findall(r'End\(trial, "(\w+)"', code))
    assert sorted(listed) == sorted(written)


def test_the_combination_is_logged_beside_the_condition():
    # trialCombinationId, the trial's row of Settings_Combinations (TrialDraw.BuildConditions' order), follows trialConditionId.
    root = Path(__file__).parents[1]
    names = list(yaml.safe_load((root / "schemas" / "trial-columns.yml").read_text(encoding="utf-8")))
    assert names[names.index("trialConditionId") + 1] == "trialCombinationId"
    row = (root / "src" / "TaskLogic" / "TrialRow.cs").read_text(encoding="utf-8")
    assert re.search(r"int trialConditionId;.*\n\s+public int trialCombinationId;", row)


def test_the_trial_types_are_the_ones_x_trial_types_derives():
    # trialType holds the drawn condition's derived trialType: its values are the names TRIAL_TYPES gives, in
    # coen-dome-decision-making's words.
    root = Path(__file__).parents[1]
    listed = yaml.safe_load((root / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))["trialType"]["values"]
    from ucl_open_coen_dome_navigation.task import TRIAL_TYPES

    assert sorted(listed) == sorted(rule["trialType"] for rule in TRIAL_TYPES)
    assert set(listed) <= {"visual", "auditory", "audiovisualCoherent", "neutral", "visualTruncated", "auditoryTruncated", "audiovisualCoherentTruncated"}


STREAMS = {"WorkflowData_StimulusState": ("stimulus-state-columns.yml", "StimulusStateRow"),
           "WorkflowData_SyncSquare": ("sync-square-columns.yml", "SyncSquareRow")}


@pytest.mark.parametrize("stream", STREAMS)
def test_each_stream_s_columns_are_its_row_s_fields(stream):
    # schemas/<columns>.yml describes the stream: harpTime, then its row class's public fields (src/TaskLogic/Sweep.cs) in
    # order, each with a type and a description.
    columns_file, row = STREAMS[stream]
    root = Path(__file__).parents[1]
    columns = yaml.safe_load((root / "schemas" / columns_file).read_text(encoding="utf-8"))
    code = (root / "src" / "TaskLogic" / "Sweep.cs").read_text(encoding="utf-8-sig")
    body = re.search(rf"public class {row}\s*\{{(.*?)\n\}}", code, re.S).group(1)
    fields = re.findall(r"^\s*public \w+ (\w+);", body, re.M)
    assert fields and list(columns) == ["harpTime", *fields]
    for name, column in columns.items():
        assert column["type"] in ("int", "double", "bool", "string") and column.get("description"), name
    assert columns["harpTime"]["unit"] == "s"


def test_the_manifest_copies_each_stream_s_columns():
    # ExperimentManifest copies them into manifest.json's stream_columns (ExperimentRecords' StreamColumns, NAV6).
    workflow = (Path(__file__).parents[1] / "src" / "main.bonsai").read_text(encoding="utf-8-sig")
    entries = ";".join(rf"{stream}=schemas\{columns}" for stream, (columns, _) in STREAMS.items())
    assert workflow.count(f"<StreamColumns>{entries}</StreamColumns>") == 1



def test_no_note_keeps_the_removed_start_delay():
    # P3D-L2: 3f52d39 replaced the 0.5 s delay with OnNextTick; ExperimentManifest copies these notes into every manifest.
    columns = yaml.safe_load((Path(__file__).parents[1] / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))
    assert not [name for name, column in columns.items() if "0.5 s after the experiment folder" in str(column.get("note", ""))]
