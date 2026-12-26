"""Source of the ci-pytest golden case: one pass, one failure, one skip, one expected failure."""

import pytest


def test_total_adds_entries():
    assert sum([2, 3]) == 5


def test_total_rounds_half_up():
    # Fails on purpose: Python rounds half to even.
    assert round(2.5) == 3


@pytest.mark.skip(reason="needs the sandbox gateway")
def test_refund_after_capture():
    raise AssertionError("never runs")


@pytest.mark.xfail(reason="currency conversion is not implemented", strict=True)
def test_converts_currency():
    assert "EUR" == "USD"
