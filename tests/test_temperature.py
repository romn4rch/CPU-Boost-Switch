from __future__ import annotations

import types
import unittest
from unittest.mock import Mock, patch

from app.core import temperature


class TemperatureProviderTests(unittest.TestCase):
    def tearDown(self) -> None:
        temperature.reset_temperature_state()

    def test_returns_none_when_library_unavailable(self):
        with patch("builtins.__import__", side_effect=ImportError("no clr")):
            self.assertIsNone(temperature.read_package_temperature_c())
        # Second call reuses cached None without re-attempting import.
        self.assertIsNone(temperature.read_package_temperature_c())

    def test_returns_none_and_does_not_raise_on_computer_open_failure(self):
        fake_clr = types.SimpleNamespace(AddReference=Mock(side_effect=RuntimeError("boom")))
        with patch.dict("sys.modules", {"clr": fake_clr}):
            self.assertIsNone(temperature.read_package_temperature_c())

    def test_reads_package_sensor_when_present(self):
        cpu_sensor = types.SimpleNamespace(SensorType="Temperature", Name="CPU Package", Value=61.4)
        other_sensor = types.SimpleNamespace(SensorType="Temperature", Name="Core #1", Value=58.0)
        cpu_hardware = types.SimpleNamespace(
            HardwareType="Cpu",
            Update=Mock(),
            Sensors=[other_sensor, cpu_sensor],
        )
        computer = types.SimpleNamespace(Hardware=[cpu_hardware])
        temperature._computer = computer
        temperature._init_attempted = True
        self.assertEqual(temperature.read_package_temperature_c(), 61.4)

    def test_falls_back_to_first_temperature_sensor_without_package_name(self):
        core_sensor = types.SimpleNamespace(SensorType="Temperature", Name="Core #1", Value=58.0)
        cpu_hardware = types.SimpleNamespace(
            HardwareType="Cpu",
            Update=Mock(),
            Sensors=[core_sensor],
        )
        computer = types.SimpleNamespace(Hardware=[cpu_hardware])
        temperature._computer = computer
        temperature._init_attempted = True
        self.assertEqual(temperature.read_package_temperature_c(), 58.0)

    def test_returns_none_when_no_cpu_hardware_present(self):
        gpu_hardware = types.SimpleNamespace(HardwareType="GpuNvidia", Update=Mock(), Sensors=[])
        computer = types.SimpleNamespace(Hardware=[gpu_hardware])
        temperature._computer = computer
        temperature._init_attempted = True
        self.assertIsNone(temperature.read_package_temperature_c())

    def test_read_errors_do_not_raise(self):
        broken_hardware = types.SimpleNamespace(
            HardwareType="Cpu",
            Update=Mock(side_effect=RuntimeError("sensor died")),
            Sensors=[],
        )
        computer = types.SimpleNamespace(Hardware=[broken_hardware])
        temperature._computer = computer
        temperature._init_attempted = True
        self.assertIsNone(temperature.read_package_temperature_c())


if __name__ == "__main__":
    unittest.main()
