"""Fails a chaos run whose tests already failed before any fault was injected.

Chaos Toolkit then skips the fault, but it reports the run as "completed" and exits 0, which reads
as a pass. This control marks such a run "failed", so chaos run exits 1.

Every experiment declares it under controls. Chaos Toolkit only warns when it cannot import a
control, so put this folder on PYTHONPATH and check with python -c "import baseline_gate" first.
"""
import logging
from typing import Any

# Chaos Toolkit's own logger, from the standard library: not every target installs logzero.
logger = logging.getLogger("chaostoolkit")


def after_experiment_control(context: Any, state: dict, **kwargs: Any) -> None:
    before = (state.get("steady_states") or {}).get("before")
    if before is not None and not before.get("steady_state_met"):
        state["status"] = "failed"
        logger.error(
            "The chaos tests failed before any fault was injected. "
            "Fix the environment or the tests first; nothing was tested under the fault."
        )
