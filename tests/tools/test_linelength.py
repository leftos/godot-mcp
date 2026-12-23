"""Tests for tools/linelength.py: the 150-character limit, line endings, which files are reported, and the --tree form."""

from __future__ import annotations

import importlib.util
import subprocess
import sys
from pathlib import Path
from types import ModuleType

import pytest

TOOL_PATH = Path(__file__).resolve().parents[2] / "tools" / "linelength.py"


def _load_tool() -> ModuleType:
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location("linelength", TOOL_PATH)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


ll = _load_tool()


def _write(path: Path, lines: list[str], ending: str = "\n") -> Path:
    path.write_bytes(ending.join(lines).encode("utf-8") + ending.encode("utf-8"))
    return path


def test_a_150_character_line_passes(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(tmp_path / "Ok.cs", ["x" * 150])
    assert ll.main([str(source)]) == 0
    assert capsys.readouterr().out == ""


def test_a_151_character_line_fails_with_its_path_and_line(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(tmp_path / "Long.cs", ["short", "y" * 151, "short"])
    assert ll.main([str(source)]) == 1
    assert f"{source}:2: 151 characters (limit 150)" in capsys.readouterr().out


def test_crlf_endings_are_not_counted(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(tmp_path / "Crlf.cs", ["z" * 150, "z" * 150], ending="\r\n")
    assert ll.main([str(source)]) == 0
    assert capsys.readouterr().out == ""


def test_a_file_with_no_long_lines_exits_0(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(tmp_path / "Short.cs", ["namespace A;", "", "internal sealed class B { }"])
    assert ll.main([str(source)]) == 0
    assert capsys.readouterr().out == ""


def test_several_files_report_only_the_bad_one(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    good = _write(tmp_path / "Good.cs", ["a" * 150])
    bad = _write(tmp_path / "Bad.cs", ["b" * 10, "b" * 10, "b" * 160])
    also_good = _write(tmp_path / "AlsoGood.cs", ["c" * 20])
    assert ll.main([str(good), str(bad), str(also_good)]) == 1
    out = capsys.readouterr().out
    assert out.splitlines() == [f"{bad}:3: 160 characters (limit 150)"]


def _git(folder: Path, *words: str) -> None:
    subprocess.run(["git", "-C", str(folder), *words], capture_output=True, timeout=60, check=True)


@pytest.fixture
def repo(tmp_path: Path) -> Path:
    """An empty git repo."""
    folder = tmp_path / "repo"
    folder.mkdir()
    _git(folder, "init", "--quiet")
    return folder


def test_the_tree_form_reports_a_long_line_of_a_tracked_file(repo: Path, capsys: pytest.CaptureFixture[str]) -> None:
    (repo / "src").mkdir()
    source = _write(repo / "src" / "Tracked.cs", ["short", "t" * 151])
    _write(repo / "Notes.txt", ["n" * 151])
    _git(repo, "add", ".")
    assert ll.main(["--tree", str(repo)]) == 1
    assert capsys.readouterr().out.splitlines() == [f"{source}:2: 151 characters (limit 150)"]


def test_the_tree_form_reports_a_long_line_of_an_untracked_file(repo: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(repo / "Untracked.cs", ["u" * 151])
    assert ll.main(["--tree", str(repo)]) == 1
    assert capsys.readouterr().out.splitlines() == [f"{source}:1: 151 characters (limit 150)"]


def test_the_tree_form_passes_over_an_ignored_file(repo: Path, capsys: pytest.CaptureFixture[str]) -> None:
    _write(repo / ".gitignore", ["obj/"])
    (repo / "obj").mkdir()
    _write(repo / "obj" / "Ignored.cs", ["i" * 151])
    assert ll.main(["--tree", str(repo)]) == 0
    assert capsys.readouterr().out == ""


def test_the_tree_form_skips_a_tracked_file_deleted_from_disk(repo: Path, capsys: pytest.CaptureFixture[str]) -> None:
    source = _write(repo / "Deleted.cs", ["d" * 151])
    _git(repo, "add", ".")
    source.unlink()
    assert ll.main(["--tree", str(repo)]) == 0
    assert capsys.readouterr().out == ""


def test_the_tree_form_exits_2_outside_a_git_repo(tmp_path: Path, capsys: pytest.CaptureFixture[str], monkeypatch: pytest.MonkeyPatch) -> None:
    # Keeps git from finding a repo above the temp folder.
    monkeypatch.setenv("GIT_CEILING_DIRECTORIES", str(tmp_path.parent))
    _write(tmp_path / "Long.cs", ["l" * 151])
    assert ll.main(["--tree", str(tmp_path)]) == 2
    captured = capsys.readouterr()
    assert captured.out == ""
    assert "not a git repository" in captured.err
