from __future__ import annotations

import json
from pathlib import Path
from unittest.mock import Mock

import pytest

from app.core.power_controller import ApplyResult, PowerStatus
from app.core.user_profiles import (
    ProfileApplicator,
    ProfileConfig,
    ProfileStore,
    desired_profile_modes,
)


def test_profile_store_round_trips_defaults_and_user_rules(tmp_path: Path):
    store = ProfileStore(tmp_path / "profiles.json")
    assert store.load() == ProfileConfig()

    config = ProfileConfig.from_json(
        {
            "enabled": True,
            "power_source": {"enabled": True, "ac_mode": 2, "dc_mode": 0},
            "processes": {
                "enabled": True,
                "rules": [{"exe": "game.exe", "mode": 5}],
                "exclusions": ["safe.exe"],
            },
            "process_interval_seconds": 10,
        }
    )
    store.save(config)
    assert store.load() == config
    assert json.loads(store.path.read_text(encoding="utf-8"))["enabled"] is True


@pytest.mark.parametrize(
    "raw",
    [
        {"enabled": "yes"},
        {"power_source": {"ac_mode": 7}},
        {"processes": {"rules": [{"exe": "../unsafe.exe", "mode": 2}]}},
        {"processes": {"rules": [{"exe": "missing-mode.exe"}]}},
        {"process_interval_seconds": 1},
    ],
)
def test_profile_config_rejects_malformed_values(raw):
    with pytest.raises((TypeError, ValueError)):
        ProfileConfig.from_json(raw)


def test_process_rules_only_override_active_source_and_exclusions_win():
    config = ProfileConfig(
        enabled=True,
        power_source_enabled=True,
        ac_mode=2,
        dc_mode=0,
        process_rules_enabled=True,
        process_rules=(("game.exe", 5),),
        exclusions=("game.exe",),
    )
    assert desired_profile_modes(config, True, {"game.exe"}) == (2, 0)
    config = ProfileConfig(
        enabled=True,
        power_source_enabled=True,
        ac_mode=2,
        dc_mode=0,
        process_rules_enabled=True,
        process_rules=(("game.exe", 5),),
    )
    assert desired_profile_modes(config, False, {"GAME.EXE"}) == (2, 5)
    assert desired_profile_modes(ProfileConfig(), True, {"game.exe"}) == (None, None)


def test_profile_restore_only_reverts_values_still_owned_by_the_app():
    applicator = ProfileApplicator()
    apply = Mock(
        return_value=ApplyResult(
            "scheme",
            2,
            None,
            2,
            6,
            True,
            False,
            True,
        )
    )
    initial = PowerStatus("scheme", "Balanced", 1, 6)
    assert applicator.reconcile(initial, (2, None), apply)
    apply.assert_called_once_with(ac_value=2, dc_value=None)

    updated = PowerStatus("scheme", "Balanced", 2, 6)
    apply.return_value = ApplyResult(
        "scheme", 1, None, 1, 6, True, False, True
    )
    assert applicator.reconcile(updated, (None, None), apply)
    assert apply.call_args_list[1].kwargs == {"ac_value": 1, "dc_value": None}


def test_profile_does_not_reapply_over_a_manual_change():
    applicator = ProfileApplicator()
    apply = Mock(
        return_value=ApplyResult("scheme", 2, None, 2, 6, True, False, True)
    )
    applicator.reconcile(PowerStatus("scheme", "Balanced", 1, 6), (2, None), apply)
    apply.reset_mock()
    assert not applicator.reconcile(
        PowerStatus("scheme", "Balanced", 1, 6), (2, None), apply
    )
    apply.assert_not_called()


def test_profile_yields_when_user_changes_a_value_it_did_not_need_to_write():
    applicator = ProfileApplicator()
    apply = Mock()
    initial = PowerStatus("scheme", "Balanced", 2, 6)
    assert not applicator.reconcile(initial, (2, None), apply)
    manual_change = PowerStatus("scheme", "Balanced", 4, 6)
    assert not applicator.reconcile(manual_change, (2, None), apply)
    apply.assert_not_called()
