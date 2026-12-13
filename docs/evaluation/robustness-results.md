# Robustness benchmark (unseen seeds, noise and ramp-rate perturbations)

Seeds 100-107 (the rules were tuned on seeds 1-12); 5 machine variants x 3 faults x 8 seeds = 120 faulted runs, plus 240 healthy-machine snapshots.

- Faulted runs: **120** — correct **120** (100.0%), abstained (undetermined / insufficient evidence) **0** (0.0%), confidently wrong **0** (0.0%)
- Healthy snapshots: **240** — false positives **0** (0.0%)

**Reality check — a trivial baseline.** Naming the cause from alarm codes alone (no telemetry, no rules) is right in 103/120 faulted runs using the fault-severity alarm (85.8%) and 115/120 using the first alarm raised (95.8%). The rule engine's margin over a lookup table is therefore only the difference to those figures: the three simulated faults are easy to tell apart once the machine has faulted, so even 10x sensor noise does not hurt. Its value is the evidence it assembles, calibrated confidence/abstention, and early warnings, not a large accuracy gap on these scenarios.

## Per variant

- baseline (unseen seeds): correct 24, abstained 0, wrong 0, no fault reached 0, false positives 0
- 3x sensor noise: correct 24, abstained 0, wrong 0, no fault reached 0, false positives 0
- 10x sensor noise (stress): correct 24, abstained 0, wrong 0, no fault reached 0, false positives 0
- slow fault ramps (0.4x): correct 24, abstained 0, wrong 0, no fault reached 0, false positives 0
- fast fault ramps (3x): correct 24, abstained 0, wrong 0, no fault reached 0, false positives 0

Scope: still the same simulator family. This measures sensitivity of the rules to noise, seeds and ramp speed; it is not validation on real equipment data.
