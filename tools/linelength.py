"""Reports every line longer than the repo's limit in the files it is given, or in every C# file of a git tree.

Usage: uv run python tools/linelength.py <file>...
       uv run python tools/linelength.py --tree <folder>

The limit is 150 characters, the ``max_line_length = 150`` of ``.editorconfig``. CSharpier wraps C#
code at that width (``.csharpierrc``) but never a comment, so this check catches the comments it
lets through. Prek passes it the C# files a commit touches; ``run.ps1 format-check`` runs the ``--tree`` form.

``--tree`` checks every C# file under the folder that git tracks or would add (untracked and not ignored). A tracked
file deleted from disk is skipped.

Each file is read as UTF-8 (a byte-order mark is not counted), and a line's length is its
characters without its line ending, ``\\r\\n`` or ``\\n``.

Each long line prints as ``<file>:<line>: <n> characters (limit 150)`` and the exit status is 1;
with none it is 0. A file that cannot be read or is not UTF-8 prints as ``<file>: <reason>`` and
fails the run too. When git cannot list the tree, its message goes to stderr and the exit status is 2, as it is for
``--tree`` without exactly one folder.
"""

from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path

LIMIT = 150
TREE_FLAG = "--tree"


def long_lines(text: str) -> list[tuple[int, int]]:
    """Returns the 1-based number and length of each line of ``text`` longer than ``LIMIT``."""
    found = []
    for number, line in enumerate(text.split("\n"), start=1):
        length = len(line.removesuffix("\r"))
        if length > LIMIT:
            found.append((number, length))
    return found


def check_file(path: str) -> list[str]:
    """Returns one problem line for each long line of the file at ``path``, or one for a file it cannot read."""
    try:
        text = Path(path).read_bytes().decode("utf-8-sig")
    except (OSError, UnicodeDecodeError) as error:
        return [f"{path}: cannot be read as UTF-8 ({error})"]
    return [f"{path}:{number}: {length} characters (limit {LIMIT})" for number, length in long_lines(text)]


def tree_files(folder: str) -> list[str]:
    """Returns the C# files under ``folder`` that git tracks or would add and that are on disk; raises CalledProcessError when git fails."""
    command = ["git", "-C", folder, "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "*.cs"]
    listed = subprocess.run(command, capture_output=True, check=True).stdout
    # A file in a merge conflict is listed once for each of its versions.
    names = dict.fromkeys(os.fsdecode(name) for name in listed.split(b"\0") if name)
    return [str(path) for path in (Path(folder) / name for name in names) if path.exists()]


def check_files(paths: list[str]) -> int:
    """Checks each file of ``paths``, prints every problem, and returns 1 if there was one, else 0."""
    problems = [problem for path in paths for problem in check_file(path)]
    for problem in problems:
        print(problem)
    return 1 if problems else 0


def main(argv: list[str]) -> int:
    """Checks the files named in ``argv``, or the tree of its ``--tree <folder>``, and returns the exit status."""
    if argv[:1] != [TREE_FLAG]:
        return check_files(argv)
    if len(argv) != 2:
        print(f"usage: linelength.py {TREE_FLAG} <folder>", file=sys.stderr)
        return 2
    try:
        paths = tree_files(argv[1])
    except subprocess.CalledProcessError as error:
        print(error.stderr.decode("utf-8", errors="replace").rstrip(), file=sys.stderr)
        return 2
    return check_files(paths)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
