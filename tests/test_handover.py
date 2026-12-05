"""The task files app-rig-control writes at launch (tests/fixtures/handover, golden files its tests/test_handover.py writes
for every stage of the share's curricula): each one this repo's task model takes (the schema, x-rules,
x-experiment-fields, x-required-conditions and the x-max-combinations cap, all in model_validate; a stored trialType is
refused, as it is derived: open_rigs.rigs.conditioned_task handover_problems). The C# draw of the same files is
HandoverTests.cs."""

import json
from pathlib import Path

import yaml
from open_rigs.rigs import conditioned_task as ct

from ucl_open_coen_dome_navigation.task import UclOpenCoenDomeNavigationTaskParameters

FIXTURES = Path(__file__).parent / "fixtures"
CONFIG = Path(__file__).parents[1] / "config"
REGENERATE = ("regenerate them: app-rig-control's tests/test_handover.py with HANDOVER_REGEN=1 and ARC_UCL_OPEN at the "
              "folder holding this checkout, then this repo's C# tests with COMBINATIONS_REGEN=1")


def test_each_golden_file_is_a_task_this_repo_takes():
    assert ct.handover_problems(UclOpenCoenDomeNavigationTaskParameters, FIXTURES) == []


def _leaves(value: object, at: str = "") -> dict:
    """{dotted path: value} of a mapping's leaves (a list is one leaf)."""
    if not isinstance(value, dict):
        return {at: value}
    return {path: v for k, child in value.items() for path, v in _leaves(child, f"{at}.{k}" if at else k).items()}


def test_each_golden_file_holds_the_task_file_s_values_where_its_stage_sets_none():
    """S7-H1 (4 Dec 2026): coen-dome-decision-making's PR #20 changed a task file default and its goldens kept the old
    one. Every value of a golden outside curriculum, trialConditions and what its stage sets (set-by-curriculum.json,
    written with the goldens) is its config/<task>.yml's."""
    folder = FIXTURES / "handover"
    sets = json.loads((folder / "set-by-curriculum.json").read_text(encoding="utf-8"))
    goldens = sorted(folder.glob("*.yml"))
    assert goldens and sorted(sets) == [p.name for p in goldens], f"set-by-curriculum.json does not name each golden: {REGENERATE}"
    problems = []
    for path in goldens:
        task = path.stem.rsplit("-", 1)[0]
        own = {"curriculum", "trialConditions", *sets[path.name]}
        golden, config = ({p: v for p, v in _leaves(yaml.safe_load(f.read_text(encoding="utf-8"))["taskParameters"]).items()
                           if not any(p == s or p.startswith(s + ".") or s.startswith(p + ".") for s in own)}
                          for f in (path, CONFIG / f"{task}.yml"))
        problems += [f"{path.name} {p}: {golden.get(p, 'absent')} in the golden, {config.get(p, 'absent')} in config/{task}.yml"
                     for p in sorted(golden.keys() | config.keys()) if golden.get(p, "absent") != config.get(p, "absent")]
    assert not problems, "The goldens are out of date with config: " + REGENERATE + "\n" + "\n".join(problems)
