"""Source of the ci-unicode golden case.

The first two ids read the same on screen but differ in bytes (precomposed and combining accent),
so a mapper that normalises text would merge two tests into one.
"""

import pytest


@pytest.mark.parametrize(
    "label",
    ["caf\u00e9", "cafe\u0301", "rocket \U0001f680"],
    ids=["caf\u00e9", "cafe\u0301", "rocket-\U0001f680"],
)
def test_label_is_kept(label):
    assert label
