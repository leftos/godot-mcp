"""Tests for run.ps1 -Engine: the refusals it gives, the routed gate calls it makes for itest and gdtest, and the
import stamp's engine identity."""

from __future__ import annotations

import json
import os
import shutil
import subprocess
from pathlib import Path

import pytest
from test_itest_groups import (
    RUN_PS1,
    SCRATCH_GROUPS,
    _change,
    _gate_args,
    _itest,
    _make_routed_repo,
    _recorded_gate_call,
)
from test_itest_routed import LOADER

# A stand-in for the repo's gate wrapper: it appends the words it was called with, one JSON line per call, to
# .tmp/gate-calls.jsonl and exits 7, so a test sees every gate call and its options.
GATE_STUB_RECORDING = """$argv = [Environment]::GetCommandLineArgs()
$at = [Array]::IndexOf($argv, '-File')
$words = @($argv | Select-Object -Skip ($at + 2))
$tmp = Join-Path (Split-Path -Parent $PSScriptRoot) '.tmp'
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
Add-Content -LiteralPath (Join-Path $tmp 'gate-calls.jsonl') -Value (ConvertTo-Json -InputObject @($words) -Compress) -Encoding utf8
exit 7
"""


def _routed_call(repo: Path, engine: str, log_name: str, ceiling: str, slot: str, inner: list[str], markers: bool = True) -> list[str]:
    """The words of one routed gate call for -Engine: the options, the engine's log, --godot, then the inner words."""
    log = str((repo / ".tmp" / log_name).resolve())
    head = ["run", "--cd", str(repo.resolve()), "--log", log, "--timeout", ceiling, "--slot", slot, "--tail", "15", "--godot", engine]
    if not markers:
        head.append("--no-markers")
    head += ["--env", "GMCP_ITEST_INNER=1"]
    return [*head, "--", *inner]


def test_an_engine_itest_with_since_names_the_engine_and_log_on_the_gate(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)
    _change(repo, "src/GodotMcp.Server/Tools/RuntimeTools.Time.cs")

    result = _itest(repo, "-Engine", "4.8.0", "-Since", "HEAD")

    assert result.returncode == 7, result.stdout + result.stderr
    selection = ",".join(["time", "csharp", *SCRATCH_GROUPS])
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "itest", "-InGate", "-Groups", selection]
    assert _recorded_gate_call(repo) == _routed_call(repo, "4.8.0", "itest-gate-4.8.0.log", "1800", "heavy", inner)


def test_an_explicit_472_engine_still_goes_to_the_builder(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)

    result = _itest(repo, "-Engine", "4.7.2", "-Groups", "time")

    assert result.returncode == 7, result.stdout + result.stderr
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "itest", "-InGate", "-Groups", "time"]
    assert _recorded_gate_call(repo) == _routed_call(repo, "4.7.2", "itest-gate-4.7.2.log", "1800", "heavy", inner)


@pytest.mark.parametrize(
    ("arguments", "message"),
    [
        (["build", "-Engine", "4.8.0"], "-Engine takes gdtest and itest only."),
        (["build", "-Engine", "4.8"], "-Engine takes gdtest and itest only."),
        (
            ["itest", "-Engine", "4.8.0", "-InGate"],
            "itest -InGate runs on the engine its gate gave it; pass -Engine to the outer itest.",
        ),
        (
            ["itest", "-Engine", "4.8", "-InGate"],
            "itest -InGate runs on the engine its gate gave it; pass -Engine to the outer itest.",
        ),
        (["itest", "-Engine", "4.8", "-Groups", "time"], "-Engine '4.8' is not a version such as 4.8.0."),
        (["itest", "-Engine", "4.8.0;x", "-Groups", "time"], "-Engine '4.8.0;x' is not a version such as 4.8.0."),
    ],
)
def test_an_engine_refusal_prints_its_message_and_calls_no_gate(tmp_path: Path, arguments: list[str], message: str) -> None:
    repo = _make_routed_repo(tmp_path)

    command = ["pwsh", "-NoProfile", "-File", str(repo / "run.ps1"), *arguments]
    result = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)

    assert result.returncode == 2, result.stdout + result.stderr
    assert result.stderr.strip() == message
    assert not _gate_args(repo).exists()


def test_an_engine_itest_filter_carries_the_engine(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)

    result = _itest(repo, "-Engine", "4.8.0", "-Filter", "*SessionStopTests")

    assert result.returncode == 7, result.stdout + result.stderr
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "itest", "-InGate", "-Filter", "*SessionStopTests"]
    assert _recorded_gate_call(repo) == _routed_call(repo, "4.8.0", "itest-gate-4.8.0.log", "1800", "heavy", inner)


def test_a_capture_filter_itest_carries_the_engine_and_its_capture_log(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)

    result = _itest(repo, "-Engine", "4.8.0", "-Filter", "*RealtimeRecordingTests")

    assert result.returncode == 7, result.stdout + result.stderr
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "itest-capture", "-Filter", "*RealtimeRecordingTests"]
    assert _recorded_gate_call(repo) == _routed_call(repo, "4.8.0", "itest-capture-gate-4.8.0.log", "420", "heavy", inner)


def test_a_capture_group_itest_carries_the_engine_and_its_capture_log(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)

    result = _itest(repo, "-Engine", "4.8.0", "-Groups", "capture")

    assert result.returncode == 7, result.stdout + result.stderr
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "itest-capture"]
    assert _recorded_gate_call(repo) == _routed_call(repo, "4.8.0", "itest-capture-gate-4.8.0.log", "420", "heavy", inner)


def _recorded_calls(repo: Path) -> list[list[str]]:
    """Every gate call the recording stub appended, with --cd and --log path values resolved."""
    path = repo / ".tmp" / "gate-calls.jsonl"
    if not path.exists():
        return []
    calls = []
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        if not line.strip():
            continue
        words = json.loads(line)
        for index in range(len(words) - 1):
            if words[index] in ("--cd", "--log"):
                words[index + 1] = str(Path(words[index + 1]).resolve())
        calls.append(words)
    return calls


def _env_without_godot() -> dict[str, str]:
    """The test's environment with GODOT_PATH removed and every PATH entry naming Godot left out."""
    env = {key: value for key, value in os.environ.items() if key.upper() != "GODOT_PATH"}
    for key, value in list(env.items()):
        if key.upper() == "PATH":
            env[key] = os.pathsep.join(entry for entry in value.split(os.pathsep) if "godot" not in entry.lower())
    return env


def test_gdtest_with_an_engine_goes_out_as_one_routed_gate_without_a_local_godot(tmp_path: Path) -> None:
    repo = _make_routed_repo(tmp_path)
    (repo / "tools" / "gate.ps1").write_text(GATE_STUB_RECORDING, encoding="utf-8", newline="\n")

    command = ["pwsh", "-NoProfile", "-File", str(repo / "run.ps1"), "gdtest", "-Engine", "4.8.0"]
    result = subprocess.run(command, capture_output=True, text=True, timeout=120, check=False, env=_env_without_godot())

    assert result.returncode == 7, result.stdout + result.stderr
    assert "gdtest: no FAIL line in .tmp/gdtest-gate-4.8.0.log; read the log for the cause" in result.stdout.splitlines()
    inner = ["pwsh", "-NoProfile", "-File", "run.ps1", "gdtest"]
    expected = _routed_call(repo, "4.8.0", "gdtest-gate-4.8.0.log", "300", "light", inner, markers=False)
    assert _recorded_calls(repo) == [expected]


STALE_DRIVER = (
    """param([string]$RunPs1, [string]$Stamp, [string]$Dir, [string]$Godot, [switch]$Write)
$ErrorActionPreference = 'Stop'
$Names = @('Get-GdtestStampContent', 'Test-GdtestImportStale')
"""
    + LOADER
    + """$gdtestStamp = $Stamp
$gdtestDir = $Dir
if ($Write) {
    Set-Content -LiteralPath $gdtestStamp -Value (Get-GdtestStampContent -Godot $Godot) -NoNewline
    exit 0
}
if (Test-GdtestImportStale -Godot $Godot) { Write-Output 'stale' } else { Write-Output 'fresh' }
"""
)

OLD = 1_700_000_000
NEW = 1_700_000_100


def _pwsh_exe() -> str:
    exe = shutil.which("pwsh")
    assert exe is not None, "pwsh is not on PATH"
    return exe


def _stale_fixture(tmp_path: Path) -> tuple[Path, Path, Path]:
    """A bridge folder holding one script, and the stamp path inside it."""
    scripts = tmp_path / "bridge"
    scripts.mkdir()
    script = scripts / "test_a.gd"
    script.write_text("extends SceneTree\n", encoding="utf-8", newline="\n")
    stamp = scripts / ".godot" / "gdtest-import.stamp"
    stamp.parent.mkdir()
    return scripts, stamp, script


def _run_stale_driver(tmp_path: Path, scripts: Path, stamp: Path, godot: str, *, write: bool = False) -> str:
    driver = tmp_path / "stale-driver.ps1"
    driver.write_text(STALE_DRIVER, encoding="utf-8", newline="\n")
    command = [
        "pwsh",
        "-NoProfile",
        "-File",
        str(driver),
        "-RunPs1",
        str(RUN_PS1),
        "-Stamp",
        str(stamp),
        "-Dir",
        str(scripts),
        "-Godot",
        godot,
    ]
    if write:
        command.append("-Write")
    result = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)
    assert result.returncode == 0, result.stderr
    assert result.stderr == ""
    return result.stdout.strip()


def test_no_import_stamp_is_stale(tmp_path: Path) -> None:
    scripts, stamp, _ = _stale_fixture(tmp_path)

    assert _run_stale_driver(tmp_path, scripts, stamp, _pwsh_exe()) == "stale"


def test_an_empty_import_stamp_is_stale(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    stamp.write_text("", encoding="utf-8", newline="\n")
    os.utime(stamp, (NEW, NEW))
    os.utime(script, (OLD, OLD))

    assert _run_stale_driver(tmp_path, scripts, stamp, _pwsh_exe()) == "stale"


def test_another_engines_import_stamp_is_stale(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    stamp.write_text(r"C:\Godot\4.8\Godot_v4.8-stable_win64_console.exe|4.8.stable.mono.official", encoding="utf-8", newline="\n")
    os.utime(stamp, (NEW, NEW))
    os.utime(script, (OLD, OLD))

    assert _run_stale_driver(tmp_path, scripts, stamp, _pwsh_exe()) == "stale"


def test_a_test_script_newer_than_the_same_engines_import_stamp_is_stale(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    godot = _pwsh_exe()
    _run_stale_driver(tmp_path, scripts, stamp, godot, write=True)
    os.utime(stamp, (OLD, OLD))
    os.utime(script, (NEW, NEW))

    assert _run_stale_driver(tmp_path, scripts, stamp, godot) == "stale"


def test_the_same_engines_import_stamp_with_older_scripts_is_fresh(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    godot = _pwsh_exe()
    _run_stale_driver(tmp_path, scripts, stamp, godot, write=True)
    os.utime(script, (OLD, OLD))
    os.utime(stamp, (NEW, NEW))

    assert _run_stale_driver(tmp_path, scripts, stamp, godot) == "fresh"


def test_a_stamp_of_the_same_path_and_another_version_is_stale(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    godot = _pwsh_exe()
    _run_stale_driver(tmp_path, scripts, stamp, godot, write=True)
    path, version = stamp.read_text(encoding="utf-8").rsplit("|", 1)
    stamp.write_text(f"{path}|{version}.other", encoding="utf-8", newline="\n")
    os.utime(stamp, (NEW, NEW))
    os.utime(script, (OLD, OLD))

    assert _run_stale_driver(tmp_path, scripts, stamp, godot) == "stale"


# Runs Invoke-GdtestImport with Get-GodotPath and Invoke-Gated replaced by stubs: Invoke-Gated records how many times it
# was called and whether the stamp existed each time, and returns -Status. Prints key=value lines the test reads.
IMPORT_DRIVER = (
    """param([string]$RunPs1, [string]$Stamp, [string]$Dir, [string]$Godot, [int]$Status = 0, [int]$Calls = 1)
$ErrorActionPreference = 'Stop'
$Names = @('Get-GdtestStampContent', 'Test-GdtestImportStale', 'Invoke-GdtestImport')
"""
    + LOADER
    + """$gdtestStamp = $Stamp
$gdtestDir = $Dir
$script:gateCalls = 0
$script:stampAtGate = @()
function Get-GodotPath { return $Godot }
function Invoke-Gated {
    param([string]$Name, [int]$TimeoutSeconds, [string]$Program, [string[]]$Arguments, [string]$Slot)
    $script:gateCalls++
    if (Test-Path -LiteralPath $gdtestStamp -PathType Leaf) { $script:stampAtGate += 'present' } else { $script:stampAtGate += 'absent' }
    return $Status
}
$statuses = @()
for ($trial = 0; $trial -lt $Calls; $trial++) {
    $statuses += (Invoke-GdtestImport)
}
Write-Output "statuses=$($statuses -join ',')"
Write-Output "gateCalls=$($script:gateCalls)"
Write-Output "stampAtGate=$($script:stampAtGate -join ',')"
Write-Output "current=$(Get-GdtestStampContent -Godot $Godot)"
if (Test-Path -LiteralPath $gdtestStamp -PathType Leaf) {
    Write-Output "stamp=$(Get-Content -LiteralPath $gdtestStamp -Raw)"
} else {
    Write-Output 'stamp=<absent>'
}
"""
)


def _run_import_driver(tmp_path: Path, scripts: Path, stamp: Path, godot: str, *, status: int = 0, calls: int = 1) -> dict[str, str]:
    """Runs Invoke-GdtestImport against the stubs; returns the key=value lines it printed."""
    driver = tmp_path / "import-driver.ps1"
    driver.write_text(IMPORT_DRIVER, encoding="utf-8", newline="\n")
    command = [
        "pwsh",
        "-NoProfile",
        "-File",
        str(driver),
        "-RunPs1",
        str(RUN_PS1),
        "-Stamp",
        str(stamp),
        "-Dir",
        str(scripts),
        "-Godot",
        godot,
        "-Status",
        str(status),
        "-Calls",
        str(calls),
    ]
    result = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stderr == ""
    fields = {}
    for line in result.stdout.splitlines():
        if "=" in line and not line.startswith("gdtest:"):
            key, _, value = line.partition("=")
            fields[key.strip()] = value.strip()
    return fields


def test_a_failed_import_removes_another_engines_stamp_and_returns_its_status(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    stamp.write_text(r"C:\Godot\4.8\Godot_v4.8-stable_win64_console.exe|4.8.stable.mono.official", encoding="utf-8", newline="\n")
    os.utime(stamp, (NEW, NEW))
    os.utime(script, (OLD, OLD))

    fields = _run_import_driver(tmp_path, scripts, stamp, _pwsh_exe(), status=1)

    assert fields["statuses"] == "1"
    assert fields["gateCalls"] == "1"
    assert fields["stampAtGate"] == "absent"
    assert fields["stamp"] == "<absent>"
    assert not stamp.exists()


def test_a_successful_import_writes_the_current_engines_stamp_and_a_second_call_skips_the_gate(tmp_path: Path) -> None:
    scripts, stamp, script = _stale_fixture(tmp_path)
    stamp.write_text(r"C:\Godot\4.8\Godot_v4.8-stable_win64_console.exe|4.8.stable.mono.official", encoding="utf-8", newline="\n")
    os.utime(stamp, (NEW, NEW))
    os.utime(script, (OLD, OLD))

    fields = _run_import_driver(tmp_path, scripts, stamp, _pwsh_exe(), calls=2)

    assert fields["statuses"] == "0,0"
    assert fields["gateCalls"] == "1"
    assert fields["stampAtGate"] == "absent"
    assert fields["stamp"] == fields["current"]
    assert fields["current"].count("|") == 1
