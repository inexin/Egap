"""Paths for the local test runner and spreadsheet fixture generators."""

from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def checkout_path(path):
    """Resolve relative paths and links before checking the checkout boundary."""
    resolved = Path(path).resolve()
    if not resolved.is_relative_to(ROOT) or any(p.casefold() == ".git" for p in resolved.relative_to(ROOT).parts):
        raise SystemExit(f"Expected a path inside the Egap checkout, outside Git metadata: {path}")
    return resolved


def output_path(folder, name):
    """Keep generated files in their selected directory, even if a file already exists."""
    path = folder / name
    if path.resolve() != path:
        raise SystemExit(f"Expected a direct output path: {path}")
    return path
