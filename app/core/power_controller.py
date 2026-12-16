from __future__ import annotations

import locale
import logging
import os
import re
import subprocess
import time
import uuid
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path

from app.core.subprocess_utils import run_hidden

logger = logging.getLogger(__name__)

PROCESSOR_SUBGROUP_GUID = "54533251-82be-4824-96c1-47b60b740d00"
PERFBOOSTMODE_GUID = "be337238-0d82-4146-a960-4f3749d470c7"
SUPPORTED_MODES = frozenset(range(7))
_GUID_PATTERN = re.compile(
    r"(?i)\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b"
)
_HEX_VALUE_AT_END = re.compile(r"(?i):\s*(?:0x)?([0-9a-f]{1,8})\s*$")


@dataclass(frozen=True)
class PowerStatus:
    scheme_guid: str
    scheme_name: str
    ac_value: int
    dc_value: int


_KNOWN_SCHEME_NAMES = {
    "381b4222-f694-41f0-9685-ff5bb260df2e": "Balanced",
    "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c": "High performance",
    "a1841308-3541-4fab-bc81-f71556f20b4a": "Power saver",
    "e9a42b02-d5df-448d-aa00-03f14749eb61": "Ultimate Performance",
}


def friendly_scheme_name(guid: str, name: str) -> str:
    """Return an English name for built-in schemes, else the scheme's own name."""
    known = _KNOWN_SCHEME_NAMES.get((guid or "").strip().lower())
    if known:
        return known
    return (name or "").strip() or (guid or "").strip()


@dataclass(frozen=True)
class ApplyResult:
    scheme_guid: str
    requested_ac: int | None
    requested_dc: int | None
    actual_ac: int | None
    actual_dc: int | None
    ac_written: bool
    dc_written: bool
    scheme_activated: bool


class PowerCfgError(RuntimeError):
    def __init__(
        self,
        message: str,
        *,
        command: Sequence[str],
        returncode: int | None,
        stdout: str,
        stderr: str,
        setting_hidden: bool = False,
    ) -> None:
        detail = stderr.strip() or stdout.strip()
        super().__init__(f"{message} {detail}" if detail else message)
        self.command = tuple(command)
        self.returncode = returncode
        self.stdout = stdout
        self.stderr = stderr
        self.setting_hidden = setting_hidden


class ApplyError(RuntimeError):
    def __init__(self, result: ApplyResult, errors: Sequence[str]) -> None:
        self.result = result
        self.errors = tuple(errors)
        pieces = []
        if result.ac_written:
            pieces.append("AC written")
        elif result.requested_ac is not None:
            pieces.append("AC not written")
        if result.dc_written:
            pieces.append("DC written")
        elif result.requested_dc is not None:
            pieces.append("DC not written")
        summary = "; ".join(pieces) or "no changes applied"
        super().__init__(f"{summary}. " + " ".join(self.errors))


class PowerController:
    """Reads and updates PERFBOOSTMODE using validated powercfg arguments."""

    def __init__(self, timeout: float = 10.0) -> None:
        if timeout <= 0:
            raise ValueError("timeout must be positive")
        self.timeout = timeout

    def get_status(self) -> PowerStatus:
        scheme_guid, scheme_name, _ = self._active_scheme()
        try:
            ac_value, dc_value, _, _ = self._read_values(scheme_guid)
        except PowerCfgError as exc:
            if "missing the PERFBOOSTMODE setting GUID" not in str(exc):
                raise
            diagnostic_command = [
                "powercfg",
                "/qh",
                scheme_guid,
                PROCESSOR_SUBGROUP_GUID,
            ]
            try:
                diagnostic = self._run(diagnostic_command)
            except PowerCfgError:
                raise exc
            if any(
                guid.lower() == PERFBOOSTMODE_GUID
                for guid in _GUID_PATTERN.findall(diagnostic.stdout)
            ):
                raise PowerCfgError(
                    "PERFBOOSTMODE is hidden in the current power plan. "
                    "Windows does not show hidden settings with the regular query. "
                    "Visibility was not changed; use the separate unhide "
                    "action if you want to expose the setting.",
                    command=diagnostic_command,
                    returncode=diagnostic.returncode,
                    stdout=diagnostic.stdout,
                    stderr=diagnostic.stderr,
                    setting_hidden=True,
                ) from exc
            raise PowerCfgError(
                "PERFBOOSTMODE is missing from this plan's settings or "
                "is not provided by Windows/OEM. Nothing was changed automatically.",
                command=diagnostic_command,
                returncode=diagnostic.returncode,
                stdout=diagnostic.stdout,
                stderr=diagnostic.stderr,
            ) from exc
        return PowerStatus(scheme_guid, scheme_name, ac_value, dc_value)

    def unhide_perfboostmode(self) -> None:
        """Explicitly expose PERFBOOSTMODE; callers must obtain user confirmation."""
        command = [
            "powercfg",
            "/attributes",
            PROCESSOR_SUBGROUP_GUID,
            PERFBOOSTMODE_GUID,
            "-ATTRIB_HIDE",
        ]
        self._run(command)

    def export_active_scheme(self, file_path: str | os.PathLike[str]) -> Path:
        path = _validated_power_scheme_path(file_path)
        scheme_guid, _, _ = self._active_scheme()
        self._run(["powercfg", "/export", str(path), scheme_guid])
        return path

    def import_power_scheme(
        self, file_path: str | os.PathLike[str], *, activate: bool = True
    ) -> str:
        path = _validated_power_scheme_path(file_path, must_exist=True)
        imported_guid = str(uuid.uuid4())
        self._run(["powercfg", "/import", str(path), imported_guid])
        if activate:
            self._run(["powercfg", "/setactive", imported_guid])
        return imported_guid

    def apply(
        self, *, ac_value: int | None = None, dc_value: int | None = None
    ) -> ApplyResult:
        if ac_value is None and dc_value is None:
            raise ValueError("Specify at least one AC or DC value.")
        if ac_value is not None:
            self._validate_mode(ac_value)
        if dc_value is not None:
            self._validate_mode(dc_value)

        scheme_guid, _, _ = self._active_scheme()
        ac_written = False
        dc_written = False
        activated = False
        errors: list[str] = []

        if ac_value is not None:
            try:
                self._write_value(scheme_guid, "ac", ac_value)
                ac_written = True
            except PowerCfgError as exc:
                errors.append(f"AC: {exc}")

        if dc_value is not None:
            try:
                self._write_value(scheme_guid, "dc", dc_value)
                dc_written = True
            except PowerCfgError as exc:
                errors.append(f"DC: {exc}")

        if ac_written or dc_written:
            command = ["powercfg", "/setactive", scheme_guid]
            try:
                self._run(command)
                activated = True
            except PowerCfgError as exc:
                errors.append(f"Plan activation: {exc}")

        actual_ac: int | None = None
        actual_dc: int | None = None
        verification_output = ""
        verification_stderr = ""
        try:
            (
                actual_ac,
                actual_dc,
                verification_output,
                verification_stderr,
            ) = self._read_values(scheme_guid)
        except PowerCfgError as exc:
            errors.append(f"Result verification: {exc}")

        if actual_ac is not None and ac_value is not None and actual_ac != ac_value:
            errors.append(
                self._verification_error(
                    scheme_guid,
                    "AC",
                    ac_value,
                    actual_ac,
                    verification_output,
                    verification_stderr,
                )
            )
        if actual_dc is not None and dc_value is not None and actual_dc != dc_value:
            errors.append(
                self._verification_error(
                    scheme_guid,
                    "DC",
                    dc_value,
                    actual_dc,
                    verification_output,
                    verification_stderr,
                )
            )

        result = ApplyResult(
            scheme_guid=scheme_guid,
            requested_ac=ac_value,
            requested_dc=dc_value,
            actual_ac=actual_ac,
            actual_dc=actual_dc,
            ac_written=ac_written,
            dc_written=dc_written,
            scheme_activated=activated,
        )
        if errors:
            raise ApplyError(result, errors)
        return result

    def _active_scheme(self) -> tuple[str, str, str]:
        command = ["powercfg", "/getactivescheme"]
        result = self._run(command)
        guids = _GUID_PATTERN.findall(result.stdout)
        unique_guids = list(dict.fromkeys(guid.lower() for guid in guids))
        if len(unique_guids) != 1:
            raise self._parse_error(
                "Could not unambiguously determine the active power plan GUID.",
                command,
                result.returncode,
                result.stdout,
                result.stderr,
            )
        scheme_guid = self._validate_guid(unique_guids[0], "active plan")
        name_match = re.search(r"\(([^()]*)\)\s*$", result.stdout.strip())
        scheme_name = name_match.group(1).strip() if name_match else "Active plan"
        return scheme_guid, scheme_name, result.stdout

    def _read_values(self, scheme_guid: str) -> tuple[int, int, str, str]:
        scheme_guid = self._validate_guid(scheme_guid, "plan")
        self._validate_guid(PROCESSOR_SUBGROUP_GUID, "processor subgroup")
        self._validate_guid(PERFBOOSTMODE_GUID, "PERFBOOSTMODE setting")
        command = [
            "powercfg",
            "/query",
            scheme_guid,
            PROCESSOR_SUBGROUP_GUID,
        ]
        result = self._run(command)
        try:
            setting_output = _extract_guid_block(result.stdout, PERFBOOSTMODE_GUID)
            ac_value, dc_value = parse_ac_dc_values(setting_output)
        except ValueError as exc:
            raise self._parse_error(
                str(exc),
                command,
                result.returncode,
                result.stdout,
                result.stderr,
            ) from exc
        return ac_value, dc_value, result.stdout, result.stderr

    def _write_value(self, scheme_guid: str, power_source: str, value: int) -> None:
        scheme_guid = self._validate_guid(scheme_guid, "plan")
        self._validate_guid(PROCESSOR_SUBGROUP_GUID, "processor subgroup")
        self._validate_guid(PERFBOOSTMODE_GUID, "PERFBOOSTMODE setting")
        self._validate_mode(value)
        if power_source not in {"ac", "dc"}:
            raise ValueError("power_source must be 'ac' or 'dc'")
        option = "/setacvalueindex" if power_source == "ac" else "/setdcvalueindex"
        command = [
            "powercfg",
            option,
            scheme_guid,
            PROCESSOR_SUBGROUP_GUID,
            PERFBOOSTMODE_GUID,
            str(value),
        ]
        self._run(command)

    def _run(self, command: list[str]) -> subprocess.CompletedProcess[str]:
        started_at = time.perf_counter()
        try:
            result = run_hidden(command, timeout=self.timeout)
        except subprocess.TimeoutExpired as exc:
            duration_ms = round((time.perf_counter() - started_at) * 1000)
            stdout = decode_powercfg_output(exc.stdout)
            stderr = decode_powercfg_output(exc.stderr)
            self._log_command(
                command, None, stdout, stderr, "timeout", duration_ms
            )
            raise PowerCfgError(
                f"powercfg exceeded the {self.timeout:g} s timeout.",
                command=command,
                returncode=None,
                stdout=stdout,
                stderr=stderr,
            ) from exc
        except OSError as exc:
            duration_ms = round((time.perf_counter() - started_at) * 1000)
            self._log_command(
                command, None, "", str(exc), "launch failure", duration_ms
            )
            raise PowerCfgError(
                f"Could not start powercfg: {exc}",
                command=command,
                returncode=None,
                stdout="",
                stderr=str(exc),
            ) from exc

        stdout = decode_powercfg_output(result.stdout)
        stderr = decode_powercfg_output(result.stderr)
        duration_ms = round((time.perf_counter() - started_at) * 1000)
        if result.returncode != 0:
            self._log_command(
                command, result.returncode, stdout, stderr, "failure", duration_ms
            )
            raise PowerCfgError(
                f"powercfg exited with code {result.returncode}.",
                command=command,
                returncode=result.returncode,
                stdout=stdout,
                stderr=stderr,
            )
        self._log_command(
            command, result.returncode, stdout, stderr, "success", duration_ms
        )
        return subprocess.CompletedProcess(result.args, result.returncode, stdout, stderr)

    @staticmethod
    def _validate_guid(value: str, label: str) -> str:
        if not isinstance(value, str) or _GUID_PATTERN.fullmatch(value) is None:
            raise ValueError(f"Invalid {label} GUID: {value!r}")
        try:
            return str(uuid.UUID(value))
        except ValueError as exc:
            raise ValueError(f"Invalid {label} GUID: {value!r}") from exc

    @staticmethod
    def _validate_mode(value: int) -> None:
        if isinstance(value, bool) or not isinstance(value, int) or value not in SUPPORTED_MODES:
            raise ValueError("PERFBOOSTMODE must be an integer from 0 to 6.")

    @staticmethod
    def _parse_error(
        message: str,
        command: Sequence[str],
        returncode: int | None,
        stdout: str,
        stderr: str,
    ) -> PowerCfgError:
        PowerController._log_command(
            command, returncode, stdout, stderr, "parse/verification failure"
        )
        return PowerCfgError(
            message,
            command=command,
            returncode=returncode,
            stdout=stdout,
            stderr=stderr,
        )

    @staticmethod
    def _verification_error(
        scheme_guid: str,
        source: str,
        requested: int,
        actual: int,
        stdout: str,
        stderr: str,
    ) -> str:
        command = [
            "powercfg",
            "/query",
            scheme_guid,
            PROCESSOR_SUBGROUP_GUID,
        ]
        message = (
            f"powercfg reported success, but re-reading returned "
            f"{source}={actual} instead of {requested}."
        )
        logger.error(
            "powercfg verification mismatch: command=%r (Windows: %s); "
            "returncode=0; stdout=%r; stderr=%r",
            command,
            subprocess.list2cmdline(command),
            stdout,
            stderr,
        )
        return message

    @staticmethod
    def _log_command(
        command: Sequence[str],
        returncode: int | None,
        stdout: str,
        stderr: str,
        reason: str,
        duration_ms: int | None = None,
    ) -> None:
        log = logger.info if reason == "success" else logger.error
        log(
            "powercfg %s: duration_ms=%r; argv=%r; command=%s; "
            "returncode=%r; stdout=%r; stderr=%r",
            reason,
            duration_ms,
            list(command),
            subprocess.list2cmdline(list(command)),
            returncode,
            _limit_log_text(stdout),
            _limit_log_text(stderr),
        )


def _validated_power_scheme_path(
    file_path: str | os.PathLike[str], *, must_exist: bool = False
) -> Path:
    if not isinstance(file_path, (str, os.PathLike)):
        raise TypeError("Specify the power plan file path.")
    raw_path = os.fspath(file_path)
    if "\x00" in raw_path:
        raise ValueError("The power plan path contains an invalid character.")
    path = Path(raw_path).expanduser().resolve()
    if path.suffix.casefold() != ".pow":
        raise ValueError("The power plan backup must have a .pow extension.")
    if must_exist and (not path.is_file() or path.stat().st_size == 0):
        raise ValueError("The backup file is missing or empty.")
    if not must_exist and not path.parent.is_dir():
        raise ValueError("The backup folder does not exist.")
    return path


def _limit_log_text(text: str, limit: int = 8000) -> str:
    if len(text) <= limit:
        return text
    return text[:limit] + f"… [truncated, {len(text)} characters total]"


def decode_powercfg_output(output: bytes | str | None) -> str:
    if output is None:
        return ""
    if isinstance(output, str):
        return output
    encodings = ["utf-8-sig"]
    if os.name == "nt":
        try:
            import ctypes

            for codepage in (
                ctypes.windll.kernel32.GetConsoleOutputCP(),
                ctypes.windll.kernel32.GetOEMCP(),
                ctypes.windll.kernel32.GetACP(),
            ):
                if codepage:
                    encodings.append(f"cp{codepage}")
        except (AttributeError, OSError):
            pass
    try:
        encodings.append(locale.getpreferredencoding(False))
    except (LookupError, ValueError):
        pass
    encodings.extend(("cp866", "cp1251"))
    decoded_candidates: list[str] = []
    for encoding in dict.fromkeys(encodings):
        try:
            decoded_candidates.append(output.decode(encoding))
        except (LookupError, UnicodeDecodeError):
            continue
    if decoded_candidates:
        return max(decoded_candidates, key=_decode_quality)
    return output.decode("utf-8", errors="replace")


def _decode_quality(text: str) -> tuple[int, int]:
    cyrillic = sum(
        1
        for char in text
        if "\u0400" <= char <= "\u04ff"
    )
    non_cyrillic_extended = sum(
        1
        for char in text
        if ord(char) > 0x7F and not ("\u0400" <= char <= "\u04ff")
    )
    return cyrillic - 2 * non_cyrillic_extended, cyrillic


def _extract_guid_block(output: str, expected_guid: str) -> str:
    expected = PowerController._validate_guid(expected_guid, "setting")
    lines = output.splitlines()
    start = next(
        (
            index
            for index, line in enumerate(lines)
            if any(guid.lower() == expected for guid in _GUID_PATTERN.findall(line))
        ),
        None,
    )
    if start is None:
        raise ValueError(
            f"powercfg output is missing the PERFBOOSTMODE setting GUID ({expected})."
        )
    end = len(lines)
    for index in range(start + 1, len(lines)):
        if _GUID_PATTERN.search(lines[index]):
            end = index
            break
    return "\n".join(lines[start:end])


def parse_ac_dc_values(output: str) -> tuple[int, int]:
    """Parse current AC/DC indices, falling back to their stable trailing order."""
    candidates: list[tuple[str, int]] = []
    for line in output.splitlines():
        match = _HEX_VALUE_AT_END.search(line)
        if not match or _GUID_PATTERN.search(line):
            continue
        value = int(match.group(1), 16)
        lowered = line.casefold()
        if re.search(r"\bpossible\b", lowered):
            continue
        if re.search(r"\bAC\b", line, re.IGNORECASE) or "alternating current" in lowered:
            candidates.append(("ac", value))
        elif re.search(r"\bDC\b", line, re.IGNORECASE) or "direct current" in lowered:
            candidates.append(("dc", value))
        else:
            candidates.append(("", value))

    ac_values = [value for source, value in candidates if source == "ac"]
    dc_values = [value for source, value in candidates if source == "dc"]
    if ac_values and dc_values:
        return ac_values[-1], dc_values[-1]
    if len(candidates) < 2:
        raise ValueError(
            "Could not parse the current PERFBOOSTMODE AC/DC indexes from powercfg."
        )
    return candidates[-2][1], candidates[-1][1]
