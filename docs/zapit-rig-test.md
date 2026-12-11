# Zapit: rig checks before the first optogenetics experiment

Use a `test` mouse throughout; keep the laser shutter closed (or 0 mW) until step 4. Launch `config\task-abstract-corridor.yml` on a Mouse Curriculum stage with the 12 s response window (ids 3-5: S03A, S04A, S05A) and choose `optogenetics.device` on Setup: `none` or `zapitBonsai` (ZapitDaq; chosen in the task file at launch, as ZapitDaq opens only then). MATLAB Zapit is retired: `zapitMatlab` only labels old records, and a task file that says it is refused.

## Before you start

- Zapit-Bonsai: rig.yml's Zapit-Bonsai fields (`zapit.device` and its lines) and the Zapit tab's setup (scanner, sample, bank) and the Zapit camera's video crop (`Zapit-Main.VideoCrop`, the recorded frame's crop, taken until Go) done before Go: Go stops the workflow unless the metric `Zapit-Main.VideoCrop` reads `Cropped #n ...` or `Full Frame #n`.
- The trigger line is the Behavior board line `behaviorBoard.main.wiring` gives `ZapitTrigger` (DO3), `{ discriminatorType: TaskPulse }` in `pulseController.outputs`: the width is the task's, written at Go (OptoExperiment.TriggerPulseWidthMs; 15300 ms for a 12 s stage at any ramp-down), 61000 ms from Start until then. It must be cabled to the Zapit DAQ trigger input. Also check rig.yml's lick thresholds and the left valve's calibration (BACKLOG).
- If app-rig-control refuses to launch over names not in the lab's Data Dictionary, add them on its Lab Names page, with Pip's OK (the dictionary is production config).

## 1. Optogenetics off

app-rig-control, `test` mouse, the opto test file, `optogenetics.device: none`; ~20 trials.
**Pass:** task as before; no `Zapit` rows in `WorkflowData_Events` and no `Settings_ZapitConditions` file; trial rows `laserPowerMw` 0, `laserCondition` 0, `laserPointsMm` empty; the trigger line (and the masking LEDs) low throughout: no DO3 edges in the Behavior board log.

## 2. Optogenetics on

Same, `optogenetics.device: zapitBonsai`, chosen before launch, with `zapitConditionsPath` and `laserPowerMw`; at least 30 trials (the first 20, `trialsBeforeLaser`, are all 0 mW: galvos move, laser off). With nobody at the wheel every trial ends as NoResponse 12 s after its first pip, when the stage's response window (`responseWindowSeconds`) closes.
**Pass:**
- ZapitDaq's events (`Zapit` rows of `WorkflowData_Events`): each trial armed during the interval, before the trial starts (the trial's start is never later for Zapit), played at the trigger, early-stopped at the outcome.
- Trial rows: `laserCondition` on every trial, with its points from the conditions file in `laserPointsMm`; `laserPowerMw` the task's `laserPowerMw` (as the bank capped it) on about 40% of trials after the first 20, 0 on the rest; `laserStarted` true on each trial past its trigger.
- `Camera-Zapit`, `Settings_ZapitConditions`, `Settings_ZapitBank`, `Settings_ZapitSample` and `Settings_ZapitScannerFit` in the experiment folder.
- The Behavior board log has the trigger line going high `laserToStimulusSeconds` before every first pip (at the trial's start with the default 0.1 s) and low once ZapitDaq is free after each outcome (it is held, not pulsed); the masking LEDs stay lit for all of that, on laser-off trials too; Zapit starts every trial (one rising edge each), including the first after a long trial; with the galvos visible or a photodiode, the stimulus starts at the trigger.

## 3. Failures (each should stop the experiment with a message)

- Zapit's setup not run (no bank loaded), at Go.
- No video crop confirmed (`Zapit-Main.VideoCrop` not sent, or refused), at Go.
- `zapitBonsai` chosen on Setup after a launch with another device (ZapitDaq stayed closed), at Go.
- A task file with `optogenetics.device: zapitMatlab` (an old record carried forward), at launch.

## 4. Laser on (power meter or photodiode)

Laser trials reach the set power; laser-off trials stay dark; at every offset the light fades over the ramp-down (not a cut: the fade is what prevents rebound); a Training Stage 1-2 (a response window that never closes) `test` trial with the wheel still goes dark 12.5 s after onset (the cap).

## If Bonsai dies mid-experiment

Close the shutter. Stopped or killed mid-trial, the trigger line (and the masking LEDs) goes low on its own once its pulse width in rig.yml has passed (15 s on the BLUE-OPTO rigs): the board runs it in pulse mode (lib-coen-rigs #16).
