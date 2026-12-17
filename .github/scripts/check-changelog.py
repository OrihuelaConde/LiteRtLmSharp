#!/usr/bin/env python3
"""Checks that the changelog names every new public member under "Added".

The new public members are the lines of the PublicAPI.Unshipped.txt files, which the build keeps in step with
the code (RS0016 and RS0017 are errors). The section checked is "## [Unreleased]" or, in a release commit that
has renamed it, "## [<Version>]" with the Version of Directory.Build.props.

A new type has to be named under "### Added"; so does a new member of a type that already shipped. The members
of a new type are covered by the type. Constructors, operators, indexers and the members that the compiler
writes for a record are not checked, and neither is a member that only changed its experimental marker.

The check looks for the bare name as a whole word, so it cannot tell `Mode` of one type from `Mode` of
another: it finds members that were forgotten, not every wrong entry.

usage: check-changelog.py [--changelog CHANGELOG.md] [--props Directory.Build.props] [--api FOLDER ...]
"""
import argparse, re, sys

DEFAULT_API = ["LiteRtLmSharp", "LiteRtLmSharp.Extensions.AI", "LiteRtLmSharp.SemanticKernel"]
MODIFIERS = ("static", "const", "abstract", "virtual", "override", "readonly", "extern", "unsafe", "ref", "new",
             "sealed", "volatile")
COMPILER_WRITTEN = {"Deconstruct", "EqualityContract", "PrintMembers", "Equals", "GetHashCode", "ToString", "Finalize"}


def strip_prefixes(line):
    """Removes the oblivious marker, the experimental id and the modifiers that precede a symbol."""
    while True:
        before = line
        line = line.lstrip()
        if line.startswith("~"):
            line = line[1:]
        line = re.sub(r"^\[[^\]]*\]", "", line)
        for word in MODIFIERS:
            if line.startswith(word + " "):
                line = line[len(word) + 1:]
        if line == before:
            return line


def strip_generics(text):
    while True:
        shorter = re.sub(r"<[^<>]*>", "", text)
        if shorter == text:
            return text
        text = shorter


def read_api(path):
    """Returns (new types, new member symbols, symbols of removed lines) of one PublicAPI.Unshipped.txt."""
    types, members, removed = [], [], set()
    for raw in open(path, encoding="utf-8-sig").read().splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("*REMOVED*"):
            removed.add(strip_prefixes(line[len("*REMOVED*"):]).split(" -> ")[0])
            continue
        line = strip_prefixes(line)
        if " -> " not in line:
            types.append(line)                                   # a type declaration has no " -> "
        else:
            members.append(line.split(" -> ", 1)[0])
    return types, members, removed


def member_name(symbol, new_types):
    """The name to look for, or None when the member is not checked."""
    if any(symbol.startswith(t + ".") for t in new_types):
        return None                                              # covered by its new type
    if "<Clone>$" in symbol or "this[" in symbol or re.search(r"(^|[. ])operator\b", symbol):
        return None
    if "(" in symbol:
        symbol = symbol[:symbol.index("(")]                      # a method: drop the parameter list
    else:
        symbol = symbol.split(" = ", 1)[0]                       # a constant or an enum value
        symbol = re.sub(r"\.(get|set|init|add|remove)$", "", symbol)
    parts = strip_generics(symbol).split(".")
    name, owner = parts[-1], parts[-2] if len(parts) > 1 else ""
    if name == owner or name in COMPILER_WRITTEN:
        return None                                              # a constructor, or written by the compiler
    return name


def section_to_check(lines, props_path):
    """Returns (heading, start index) of the section that describes what is not released yet."""
    for i, line in enumerate(lines):
        if line.startswith("## [Unreleased]"):
            return "## [Unreleased]", i
    try:
        props = open(props_path, encoding="utf-8-sig").read()
    except FileNotFoundError:
        return None, -1
    version = re.search(r"<Version>([^<]+)</Version>", props)
    baseline = re.search(r"<LiteRtLmApiBaselineVersion>([^<]+)</LiteRtLmApiBaselineVersion>", props)
    if version and baseline and version.group(1) != baseline.group(1):
        heading = f"## [{version.group(1)}]"
        for i, line in enumerate(lines):
            if line.startswith(heading):
                return heading, i
    return None, -1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--changelog", default="CHANGELOG.md")
    ap.add_argument("--props", default="Directory.Build.props")
    ap.add_argument("--api", nargs="*", default=None, help="folders that hold a PublicAPI.Unshipped.txt")
    args = ap.parse_args()

    required = []                                                # (name to find, full symbol)
    for folder in args.api if args.api is not None else DEFAULT_API:
        path = f"{folder}/PublicAPI.Unshipped.txt"
        try:
            types, members, removed = read_api(path)
        except FileNotFoundError:
            print(f"check-changelog: {path} does not exist.")
            return 2
        for t in types:
            if t not in removed:
                required.append((strip_generics(t).split(".")[-1], t))
        for m in members:
            if m in removed:
                continue                                         # the same member with another marker
            name = member_name(m, types)
            if name:
                required.append((name, m))
    required = sorted(set(required), key=lambda pair: pair[1])
    if not required:
        print("check-changelog: no new public members to name.")
        return 0

    lines = open(args.changelog, encoding="utf-8-sig").read().splitlines()
    heading, start = section_to_check(lines, args.props)
    if heading is None:
        print("check-changelog: the code has new public members, and the changelog has no '## [Unreleased]' section")
        print("(or, in a release commit, no section for the Version of Directory.Build.props):")
        for _, full in required:
            print(f"  {full}")
        return 1
    end = next((i for i in range(start + 1, len(lines)) if lines[i].startswith("## ")), len(lines))
    added, in_added = [], False
    for line in lines[start + 1:end]:
        if line.startswith("### "):
            in_added = line.strip() == "### Added"
        elif in_added:
            added.append(line)
    added_text = "\n".join(added)
    missing = [(n, f) for n, f in required
               if not re.search(r"(?<![A-Za-z0-9_])" + re.escape(n) + r"(?![A-Za-z0-9_])", added_text)]
    if missing:
        print(f"check-changelog: new public members that '### Added' of '{heading}' does not name:")
        for _, full in missing:
            print(f"  {full}")
        print("Name each one under '### Added' (a new type covers its own members).")
        return 1
    print(f"check-changelog: {len(required)} new public names, all under '### Added' of '{heading}'.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
