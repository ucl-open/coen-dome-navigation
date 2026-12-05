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


def _expected(sets: object, config: dict) -> dict:
    """{path: value} a golden's leaves are held to: config's, with each path the stage sets taken from the stage's value
    (a mapping or a list; _leaves of it) over config's leaves at, under or above that path."""
    out = dict(config)
    for path, value in sets.items():
        out = {p: v for p, v in out.items() if not (p == path or p.startswith(path + ".") or path.startswith(p + "."))}
        out.update(_leaves(value, path))
    return out


def test_each_golden_file_holds_the_curriculum_s_value_where_its_stage_sets_one_and_the_task_file_s_elsewhere():
    """S7-H1 (4 Dec 2026): coen-dome-decision-making's PR #20 changed a task file default and its goldens kept the old
    one.
    Every leaf of a golden outside curriculum is the value its stage sets at that path (set-by-curriculum.json,
    {golden: {path: value}}, written with the goldens), else its config/<task>.yml's."""
    folder = FIXTURES / "handover"
    sets = json.loads((folder / "set-by-curriculum.json").read_text(encoding="utf-8"))
    goldens = sorted(folder.glob("*.yml"))
    assert goldens and sorted(sets) == [p.name for p in goldens], f"set-by-curriculum.json does not name each golden: {REGENERATE}"
    problems = []
    for path in goldens:
        task = path.stem.rsplit("-", 1)[0]
        golden, config = (_leaves({k: v for k, v in yaml.safe_load(f.read_text(encoding="utf-8"))["taskParameters"].items()
                                   if k != "curriculum"}) for f in (path, CONFIG / f"{task}.yml"))
        if isinstance(sets[path.name], list):
            # The old format (paths only), until app-rig-control writes {path: value}: a listed path is skipped, any path
            # equal to, under or above it. This fallback can go once app-rig-control writes the new format (and the
            # goldens here are regenerated with it), so neither repo goes red whichever merges first.
            skip = sets[path.name]
            keep = lambda p: not any(p == s or p.startswith(s + ".") or s.startswith(p + ".") for s in skip)  # noqa: E731
            golden, config = ({p: v for p, v in leaves.items() if keep(p)} for leaves in (golden, config))
            want, where = config, f"config/{task}.yml"
        else:
            want, where = _expected(sets[path.name], config), f"the stage's set or config/{task}.yml"
        problems += [f"{path.name} {p}: {golden.get(p, 'absent')} in the golden, {want.get(p, 'absent')} in {where}"
                     for p in sorted(golden.keys() | want.keys()) if golden.get(p, "absent") != want.get(p, "absent")]
    assert not problems, "The goldens are out of date with config or the curriculum: " + REGENERATE + "\n" + "\n".join(problems)
