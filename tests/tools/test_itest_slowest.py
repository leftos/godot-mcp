"""Tests for the slowest-tests line run.ps1 prints for an itest group, read from the group's xUnit XML reports."""

from __future__ import annotations

import subprocess
from pathlib import Path, PurePosixPath

RUN_PS1 = Path(__file__).resolve().parents[2] / "run.ps1"

# Loads the named functions of run.ps1 alone, without running the script, under a culture whose decimal mark is a comma.
LOAD = """param([string]$RunPs1, [string]$LogDir, [int]$Status)
$ErrorActionPreference = 'Stop'
[cultureinfo]::CurrentCulture = 'de-DE'
$logDir = $LogDir
$itestNamespace = 'GodotMcp.IntegrationTests'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($RunPs1, [ref]$null, [ref]$null)
foreach ($name in NAMES) {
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

SHOW = """Show-ItestSlowest -Folder (Join-Path $LogDir 'itest-nodes.diag') -Label 'itest nodes'
"""

# Runs a process that exits with the given status and completes it as the nodes group.
COMPLETE = """function Get-GateKill { param([string]$Log) return 'gate: STALLED: it hung' }
function Show-ItestFailureBlock { param([string]$Label, [string]$Log) }
function Show-ItestLongRunning { param([string]$Folder, [string]$Label) }
$process = Start-Process -FilePath ([Environment]::ProcessPath) -ArgumentList @('-NoProfile', '-Command', "exit $Status") `
    -PassThru -NoNewWindow
Write-Output "exit=$(Complete-ItestGroup -Group 'nodes' -Lane 'untimed' -Process $process -Folder '')"
"""

# Prints the results and diagnostic folders two runs were given.
ARGUMENTS = """function Get-TestArgumentList {
    param([string]$Project, [string[]]$Classes, [string]$Method = '', [switch]$NoBuild)
    return @('test', '--project', $Project)
}
foreach ($run in 'first', 'second') {
    $arguments = (Get-ItestArgumentList -Project 'p.csproj' -Classes @() -Name 'test').Arguments
    foreach ($option in '--results-directory', '--diagnostic-output-directory', '--report-xunit-xml-filename') {
        $at = [array]::IndexOf($arguments, $option)
        Write-Output "$run$option=$(if ($at -ge 0) { $arguments[$at + 1] })"
    }
    Write-Output "$run--report-xunit-xml=$($arguments -contains '--report-xunit-xml')"
}
"""

NAMESPACE = "GodotMcp.IntegrationTests."


def _run(tmp_path: Path, names: list[str], body: str, status: int = 0) -> list[str]:
    driver = tmp_path / "driver.ps1"
    load = LOAD.replace("NAMES", ", ".join(f"'{name}'" for name in names))
    driver.write_text(load + body, encoding="utf-8", newline="\n")
    command = ["pwsh", "-NoProfile", "-File", str(driver), "-RunPs1", str(RUN_PS1), "-LogDir", str(tmp_path / ".tmp")]
    command += ["-Status", str(status)]
    result = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)

    assert result.returncode == 0, result.stderr
    assert result.stderr == ""
    return result.stdout.splitlines()


def _report(tmp_path: Path, run: str, content: str) -> Path:
    folder = tmp_path / ".tmp" / "itest-nodes.diag" / run
    folder.mkdir(parents=True)
    (folder / "tests.xml").write_text(content, encoding="utf-8", newline="\n")
    return folder


def _xml(times: dict[str, str]) -> str:
    tests = "".join(f'<test name="{NAMESPACE}{name}" time="{time}" result="Pass" />' for name, time in times.items())
    return f'<?xml version="1.0" encoding="utf-8"?><assemblies><assembly><collection>{tests}</collection></assembly></assemblies>'


def _show(tmp_path: Path) -> list[str]:
    return _run(tmp_path, ["Show-ItestSlowest"], SHOW)


def test_the_five_slowest_of_seven_are_printed_slowest_first_across_run_folders(tmp_path: Path) -> None:
    _report(tmp_path, "a-results", _xml({"ATests.One": "0.5", "ATests.Two": "12.349", "ATests.Three": "3", "ATests.Four": "0.1"}))
    _report(tmp_path, "b-results", _xml({"BTests.Five": "40.06", "BTests.Six": "2.5", "BTests.Seven": "7.28"}))

    assert _show(tmp_path) == [
        "itest nodes: slowest tests: 40.1 s BTests.Five, 12.3 s ATests.Two, 7.3 s BTests.Seven, 3.0 s ATests.Three, 2.5 s BTests.Six"
    ]


def test_fewer_than_five_tests_are_all_printed(tmp_path: Path) -> None:
    _report(tmp_path, "a-results", _xml({"ATests.One": "0.04", "ATests.Two": "1.5"}))

    assert _show(tmp_path) == ["itest nodes: slowest tests: 1.5 s ATests.Two, 0.0 s ATests.One"]


def test_a_missing_folder_prints_nothing(tmp_path: Path) -> None:
    assert _show(tmp_path) == []


def test_a_folder_with_no_report_prints_nothing(tmp_path: Path) -> None:
    (tmp_path / ".tmp" / "itest-nodes.diag" / "run1").mkdir(parents=True)

    assert _show(tmp_path) == []


def test_a_report_with_no_test_prints_nothing(tmp_path: Path) -> None:
    _report(tmp_path, "a-results", _xml({}))

    assert _show(tmp_path) == []


def test_a_report_that_cannot_be_read_says_so(tmp_path: Path) -> None:
    _report(tmp_path, "a-results", "<assemblies><assembly>")

    printed = _show(tmp_path)

    folder = tmp_path / ".tmp" / "itest-nodes.diag"
    assert len(printed) == 1, printed
    assert printed[0].startswith(f"itest nodes: could not read the test report in {folder}: "), printed


def _complete(tmp_path: Path, status: int) -> list[str]:
    _report(tmp_path, "a-results", _xml({"ATests.One": "1.27"}))
    return _run(tmp_path, ["Show-ItestSlowest", "Complete-ItestGroup"], COMPLETE, status)


def test_a_passed_group_prints_its_slowest_tests(tmp_path: Path) -> None:
    printed = _complete(tmp_path, 0)

    assert "itest nodes: slowest tests: 1.3 s ATests.One" in printed, printed
    assert "exit=0" in printed, printed


def test_a_failed_group_prints_its_slowest_tests(tmp_path: Path) -> None:
    printed = _complete(tmp_path, 1)

    assert "itest nodes: slowest tests: 1.3 s ATests.One" in printed, printed
    assert "exit=1" in printed, printed


def test_each_run_reports_into_a_new_folder_apart_from_its_diagnostics(tmp_path: Path) -> None:
    lines = _run(tmp_path, ["Get-ItestArgumentList"], ARGUMENTS)
    printed = dict(line.split("=", 1) for line in lines)

    for run in ("first", "second"):
        results = PurePosixPath(printed[f"{run}--results-directory"])
        diagnostics = PurePosixPath(printed[f"{run}--diagnostic-output-directory"])
        assert results != diagnostics
        assert not results.is_relative_to(diagnostics)
        assert printed[f"{run}--report-xunit-xml"] == "True"
        assert printed[f"{run}--report-xunit-xml-filename"] == "tests.xml"
    assert printed["first--results-directory"] != printed["second--results-directory"]
