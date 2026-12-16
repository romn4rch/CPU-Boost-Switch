from __future__ import annotations

import logging
import subprocess
import tempfile
import unittest
import uuid
from pathlib import Path
from unittest.mock import patch

from app.core.power_controller import (
    PERFBOOSTMODE_GUID,
    ApplyError,
    PowerCfgError,
    PowerController,
    _extract_guid_block,
    decode_powercfg_output,
    parse_ac_dc_values,
)

SCHEME = "381b4222-f694-41f0-9685-ff5bb260df2e"


def completed(args, output: bytes = b"", returncode: int = 0, stderr: bytes = b""):
    return subprocess.CompletedProcess(args, returncode, output, stderr)


class PowerControllerTests(unittest.TestCase):
    def test_power_scheme_export_and_import_validate_paths_and_use_argument_lists(self):
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory) / "backup.pow"
            backup = Path(directory) / "restore.pow"
            backup.write_bytes(b"mock power scheme")
            controller = PowerController()
            with patch.object(controller, "_run") as run:
                run.return_value = subprocess.CompletedProcess(
                    [], 0, f"Power Scheme GUID: {SCHEME} (Balanced)", ""
                )
                self.assertEqual(
                    controller.export_active_scheme(destination), destination.resolve()
                )
                export_call = run.call_args_list[1].args[0]
                self.assertEqual(export_call[:2], ["powercfg", "/export"])
                self.assertEqual(export_call[2], str(destination.resolve()))
                self.assertEqual(export_call[3], SCHEME)

                imported = controller.import_power_scheme(backup)
                uuid.UUID(imported)
                self.assertEqual(run.call_args_list[2].args[0][:3], [
                    "powercfg",
                    "/import",
                    str(backup.resolve()),
                ])
                self.assertEqual(run.call_args_list[2].args[0][3], imported)
                self.assertEqual(run.call_args_list[3].args[0], [
                    "powercfg",
                    "/setactive",
                    imported,
                ])
            with self.assertRaises(ValueError):
                controller.export_active_scheme(Path(directory) / "bad.txt")
            with self.assertRaises(ValueError):
                controller.import_power_scheme(Path(directory) / "missing.pow")

    def test_parses_english_ac_dc_and_hex_indices(self):
        output = """
        Current AC Power Setting Index: 0x00000002
        Current DC Power Setting Index: 00000006
        """
        self.assertEqual(parse_ac_dc_values(output), (2, 6))

    def test_parses_localized_output_by_stable_trailing_indices(self):
        output = """
        Возможный индекс параметра: 00000000
        Возможный индекс параметра: 00000001
        Текущий индекс параметра питания: 00000003
        Текущий индекс параметра питания: 00000005
        """
        self.assertEqual(parse_ac_dc_values(output), (3, 5))

    def test_selects_perfboostmode_block_by_guid(self):
        output = """
        Power Setting GUID: {00000000-0000-0000-0000-000000000000}
        Current AC Power Setting Index: 00000001
        Current DC Power Setting Index: 00000002
        Power Setting GUID: {be337238-0d82-4146-a960-4f3749d470c7}
        Current AC Power Setting Index: 00000005
        Current DC Power Setting Index: 00000006
        Power Setting GUID: {11111111-1111-1111-1111-111111111111}
        Current AC Power Setting Index: 00000003
        Current DC Power Setting Index: 00000004
        """
        block = _extract_guid_block(output, PERFBOOSTMODE_GUID)
        self.assertEqual(parse_ac_dc_values(block), (5, 6))

    def test_decodes_supported_windows_encodings(self):
        text = "Схема питания"
        self.assertEqual(decode_powercfg_output(text.encode("cp1251")), text)
        self.assertEqual(decode_powercfg_output(text.encode("cp866")), text)

    @patch("app.core.power_controller.subprocess.run")
    def test_active_scheme_is_queried_and_status_reads_both_values(self, run):
        query_output = (
            b"Power Scheme GUID: "
            + SCHEME.encode()
            + b" (Balanced)\r\n"
        )
        setting_output = (
            f"Power Setting GUID: {{{PERFBOOSTMODE_GUID}}} (Boost)\r\n".encode()
            + b"Current AC Power Setting Index: 00000002\r\n"
            b"Current DC Power Setting Index: 00000006\r\n"
        )
        run.side_effect = [
            completed(["powercfg", "/getactivescheme"], query_output),
            completed(["powercfg", "/query"], setting_output),
        ]
        status = PowerController().get_status()
        self.assertEqual((status.scheme_guid, status.scheme_name), (SCHEME, "Balanced"))
        self.assertEqual((status.ac_value, status.dc_value), (2, 6))
        self.assertEqual(run.call_args_list[0].args[0], ["powercfg", "/getactivescheme"])
        self.assertEqual(run.call_args_list[1].args[0][2], SCHEME)
        self.assertIs(run.call_args_list[0].kwargs["shell"], False)
        self.assertIn("timeout", run.call_args_list[0].kwargs)

    @patch("app.core.power_controller.subprocess.run")
    def test_sync_apply_writes_both_then_activates_and_verifies(self, run):
        run.side_effect = [
            completed([], f"Power Scheme GUID: {SCHEME} (Balanced)".encode()),
            completed([]),
            completed([]),
            completed([]),
            completed(
                [],
                f"Power Setting GUID: {{{PERFBOOSTMODE_GUID}}}\n".encode()
                + b"Current AC Power Setting Index: 00000004\n"
                b"Current DC Power Setting Index: 00000004\n",
            ),
        ]
        result = PowerController().apply(ac_value=4, dc_value=4)
        self.assertTrue(result.ac_written and result.dc_written)
        self.assertTrue(result.scheme_activated)
        self.assertEqual((result.actual_ac, result.actual_dc), (4, 4))
        self.assertEqual(run.call_args_list[1].args[0][1], "/setacvalueindex")
        self.assertEqual(run.call_args_list[2].args[0][1], "/setdcvalueindex")
        self.assertEqual(run.call_args_list[3].args[0][1], "/setactive")

    @patch("app.core.power_controller.subprocess.run")
    def test_partial_success_reports_each_source(self, run):
        run.side_effect = [
            completed([], f"Power Scheme GUID: {SCHEME}".encode()),
            completed([], returncode=5, stderr=b"Access denied"),
            completed([]),
            completed([]),
            completed(
                [],
                f"Power Setting GUID: {{{PERFBOOSTMODE_GUID}}}\n".encode()
                + b"Current AC Power Setting Index: 00000001\n"
                b"Current DC Power Setting Index: 00000006\n",
            ),
        ]
        with self.assertRaises(ApplyError) as caught:
            PowerController().apply(ac_value=1, dc_value=3)
        result = caught.exception.result
        self.assertFalse(result.ac_written)
        self.assertTrue(result.dc_written)
        self.assertIn("AC not written", str(caught.exception))
        self.assertIn("DC written", str(caught.exception))
        self.assertIn("Access denied", str(caught.exception.errors))

    @patch("app.core.power_controller.subprocess.run")
    def test_nonzero_returncode_logs_command_and_streams(self, run):
        run.return_value = completed(["powercfg"], b"out", 7, b"bad")
        with (
            self.assertLogs("app.core.power_controller", logging.ERROR) as logs,
            self.assertRaises(PowerCfgError) as caught,
        ):
            PowerController().get_status()
        self.assertEqual(caught.exception.returncode, 7)
        self.assertIn("returncode=7", logs.output[0])
        self.assertIn("stdout='out'", logs.output[0])
        self.assertIn("stderr='bad'", logs.output[0])

    def test_command_diagnostics_include_elapsed_duration(self):
        with self.assertLogs("app.core.power_controller", logging.INFO) as logs:
            PowerController._log_command(
                ["powercfg", "/getactivescheme"],
                0,
                "",
                "",
                "success",
                321,
            )
        self.assertIn("duration_ms=321", logs.output[0])

    @patch("app.core.power_controller.subprocess.run")
    def test_invalid_mode_is_rejected_before_any_command(self, run):
        with self.assertRaises(ValueError):
            PowerController().apply(ac_value=7, dc_value=1)
        run.assert_not_called()

    def test_all_supported_mode_codes_are_accepted(self):
        for mode in range(7):
            with self.subTest(mode=mode):
                PowerController._validate_mode(mode)

    @patch("app.core.power_controller.subprocess.run")
    def test_timeout_is_reported_and_logged(self, run):
        run.side_effect = subprocess.TimeoutExpired(
            ["powercfg", "/getactivescheme"], 10, output=b"partial", stderr=b"late"
        )
        with (
            self.assertLogs("app.core.power_controller", logging.ERROR) as logs,
            self.assertRaises(PowerCfgError) as caught,
        ):
            PowerController().get_status()
        self.assertIsNone(caught.exception.returncode)
        self.assertIn("partial", caught.exception.stdout)
        self.assertIn("late", caught.exception.stderr)
        self.assertIn("timeout", logs.output[0])

    @patch("app.core.power_controller.subprocess.run")
    def test_verification_mismatch_is_an_error(self, run):
        run.side_effect = [
            completed([], f"Power Scheme GUID: {SCHEME}".encode()),
            completed([]),
            completed([]),
            completed(
                [],
                f"Power Setting GUID: {{{PERFBOOSTMODE_GUID}}}\n".encode()
                + b"Current AC Power Setting Index: 00000002\n"
                b"Current DC Power Setting Index: 00000006\n",
            ),
        ]
        with self.assertRaises(ApplyError) as caught:
            PowerController().apply(ac_value=1)
        self.assertTrue(caught.exception.result.ac_written)
        self.assertTrue(any("instead of 1" in error for error in caught.exception.errors))

    @patch("app.core.power_controller.subprocess.run")
    def test_hidden_setting_is_diagnosed_without_changing_visibility(self, run):
        run.side_effect = [
            completed([], f"Power Scheme GUID: {SCHEME}".encode()),
            completed([], b"Processor settings without the hidden setting"),
            completed(
                [],
                f"Power Setting GUID: {{{PERFBOOSTMODE_GUID}}}\n".encode()
                + b"Current AC Power Setting Index: 00000002\n"
                b"Current DC Power Setting Index: 00000006\n",
            ),
        ]
        with self.assertRaises(PowerCfgError) as caught:
            PowerController().get_status()
        self.assertTrue(caught.exception.setting_hidden)
        self.assertIn("Visibility was not changed", str(caught.exception))
        self.assertEqual(
            [call.args[0][1] for call in run.call_args_list],
            ["/getactivescheme", "/query", "/qh"],
        )

    @patch("app.core.power_controller.subprocess.run")
    def test_explicit_unhide_uses_expected_powercfg_arguments(self, run):
        run.return_value = completed([])
        PowerController().unhide_perfboostmode()
        command = run.call_args.args[0]
        self.assertEqual(command[1], "/attributes")
        self.assertEqual(command[-1], "-ATTRIB_HIDE")
        self.assertEqual(run.call_count, 1)


if __name__ == "__main__":
    unittest.main()
