"""Tests for run.ps1's format-check: the three checks it runs, and which one's status it returns."""

from __future__ import annotations

import json
import subprocess
from pathlib import Path

import pytest

RUN_PS1 = Path(__file__).resolve().parents[2] / "run.ps1"

# Loads named run.ps1 functions alone, without running the script.
LOADER = """$ast = [System.Management.Automation.Language.Parser]::ParseFile($RunPs1, [ref]$null, [ref]$null)
foreach ($name in $Names) {
    $function = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    if ($null -eq $function) {
        throw "run.ps1 has no function $name"
    }
    . ([scriptblock]::Create($function.Extent.Text))
}
"""

# Runs Invoke-FormatCheck with Invoke-Logged and Invoke-Gated replaced by stubs, each of which appends its call to the
# calls file as a line of JSON and returns that call's status from -Statuses, and exits with the function's status.
DRIVER = (
    """param([string]$RunPs1, [string]$CallsFile, [string]$Statuses)
$ErrorActionPreference = 'Stop'
$Names = @('Invoke-FormatCheck')
"""
    + LOADER
    + """$root = 'ROOT'
$solution = 'SOLUTION'
$script:pending = [System.Collections.Generic.Queue[int]]::new([int[]]($Statuses -split ','))
function Invoke-Gated {
    param([string]$Name, [int]$TimeoutSeconds, [string]$Program, [string[]]$Arguments, [string]$Slot)
    $call = [ordered]@{ name = $Name; timeout = $TimeoutSeconds; program = $Program; arguments = $Arguments; slot = $Slot }
    Add-Content -LiteralPath $CallsFile -Value (ConvertTo-Json $call -Compress) -Encoding utf8
    return $script:pending.Dequeue()
}
function Invoke-Logged {
    param([string]$Name, [int]$TimeoutSeconds, [string[]]$Arguments, [string]$Slot)
    return Invoke-Gated -Name $Name -TimeoutSeconds $TimeoutSeconds -Program 'dotnet' -Arguments $Arguments -Slot $Slot
}
exit (Invoke-FormatCheck)
"""
)

EXPECTED_CALLS = [
    {
        "name": "format-check",
        "timeout": 180,
        "program": "dotnet",
        "arguments": ["csharpier", "check", "ROOT"],
        "slot": "heavy",
    },
    {
        "name": "format-check-style",
        "timeout": 180,
        "program": "dotnet",
        "arguments": ["format", "style", "SOLUTION", "--severity", "info", "--verify-no-changes"],
        "slot": "heavy",
    },
    {
        "name": "format-check-length",
        "timeout": 60,
        "program": "uv",
        "arguments": ["run", "--quiet", "python", "tools/linelength.py", "--tree", "ROOT"],
        "slot": "light",
    },
]


def _run(tmp_path: Path, statuses: str) -> tuple[subprocess.CompletedProcess[str], list[dict[str, object]]]:
    """Runs format-check's function against the stubs; returns its result and the calls it made, in order."""
    driver = tmp_path / "driver.ps1"
    driver.write_text(DRIVER, encoding="utf-8", newline="\n")
    calls = tmp_path / "calls.jsonl"
    command = ["pwsh", "-NoProfile", "-File", str(driver), "-RunPs1", str(RUN_PS1), "-CallsFile", str(calls), "-Statuses", statuses]
    result = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)
    seen = [json.loads(line) for line in calls.read_text(encoding="utf-8").splitlines()] if calls.exists() else []
    return result, seen


def test_format_check_runs_csharpier_then_the_style_pass_then_the_line_length(tmp_path: Path) -> None:
    result, calls = _run(tmp_path, "0,0,0")

    assert result.returncode == 0, result.stdout + result.stderr
    assert calls == EXPECTED_CALLS


def test_format_check_runs_every_check_when_the_first_fails(tmp_path: Path) -> None:
    result, calls = _run(tmp_path, "1,0,0")

    assert result.returncode == 1, result.stdout + result.stderr
    assert calls == EXPECTED_CALLS


@pytest.mark.parametrize(("statuses", "expected"), [("0,2,1", 2), ("1,2,0", 1), ("0,0,1", 1), ("0,0,0", 0)])
def test_format_check_returns_the_first_non_zero_status(tmp_path: Path, statuses: str, expected: int) -> None:
    result, calls = _run(tmp_path, statuses)

    assert result.returncode == expected, result.stdout + result.stderr
    assert len(calls) == 3, calls
