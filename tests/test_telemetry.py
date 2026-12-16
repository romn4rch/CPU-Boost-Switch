from __future__ import annotations

import ctypes
import types
import unittest
from unittest.mock import Mock, patch

from app.core import telemetry


class TelemetryTests(unittest.TestCase):
    @patch("app.core.telemetry.read_package_temperature_c", return_value=61.4)
    @patch("app.core.telemetry._read_cpu_usage", return_value=47.5)
    @patch("app.core.telemetry._read_frequencies", return_value=[2400, 2600])
    @patch("app.core.telemetry.os.name", "nt")
    def test_sample_averages_effective_core_frequency(self, *_mocks):
        sample = telemetry.read_telemetry()
        self.assertEqual(sample.frequency_mhz, 2500)
        self.assertEqual(sample.usage_percent, 47.5)
        self.assertEqual(sample.package_temp_c, 61.4)

    @patch(
        "app.core.telemetry.read_package_temperature_c",
        side_effect=RuntimeError("sensor backend crashed"),
    )
    @patch("app.core.telemetry._read_cpu_usage", return_value=10.0)
    @patch("app.core.telemetry._read_frequencies", return_value=[2000])
    @patch("app.core.telemetry.os.name", "nt")
    def test_sample_falls_back_to_none_when_temperature_provider_raises(self, *_mocks):
        sample = telemetry.read_telemetry()
        self.assertIsNone(sample.package_temp_c)
        self.assertEqual(sample.frequency_mhz, 2000)
        self.assertEqual(sample.usage_percent, 10.0)

    @patch("app.core.telemetry.read_package_temperature_c", return_value=None)
    @patch("app.core.telemetry._read_cpu_usage", return_value=10.0)
    @patch("app.core.telemetry._read_frequencies", return_value=[2000])
    @patch("app.core.telemetry.os.name", "nt")
    def test_sample_handles_unavailable_temperature_sensor(self, *_mocks):
        sample = telemetry.read_telemetry()
        self.assertIsNone(sample.package_temp_c)

    @patch("app.core.telemetry.os.name", "nt")
    def test_cpu_usage_uses_system_time_deltas(self):
        telemetry.reset_telemetry_state()
        times = [(0, 100, 100), (20, 200, 200)]

        def set_times(idle, kernel, user):
            idle._obj.dwLowDateTime = times[0][0]
            kernel._obj.dwLowDateTime = times[0][1]
            user._obj.dwLowDateTime = times[0][2]
            times.pop(0)
            return 1

        kernel32 = types.SimpleNamespace(GetSystemTimes=Mock(side_effect=set_times))
        with patch.object(
            ctypes, "windll", types.SimpleNamespace(kernel32=kernel32), create=True
        ):
            self.assertIsNone(telemetry._read_cpu_usage())
            self.assertEqual(telemetry._read_cpu_usage(), 90.0)
        telemetry.reset_telemetry_state()

    @patch("app.core.telemetry.os.cpu_count", return_value=2)
    @patch("app.core.telemetry.os.name", "nt")
    def test_frequency_query_reads_each_logical_processor(self, _cpu_count):
        def query(_level, _input, _input_size, output, _output_size):
            processors = ctypes.cast(
                output,
                ctypes.POINTER(telemetry._ProcessorPowerInfo * 2),
            ).contents
            processors[0].current_mhz = 1800
            processors[1].current_mhz = 2200
            return 0

        powrprof = types.SimpleNamespace(
            CallNtPowerInformation=Mock(side_effect=query)
        )
        with patch.object(
            ctypes, "windll", types.SimpleNamespace(powrprof=powrprof), create=True
        ):
            self.assertEqual(telemetry._read_frequencies(), [1800, 2200])


if __name__ == "__main__":
    unittest.main()
