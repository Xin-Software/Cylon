#!/usr/bin/env python3
"""Validate a planned release version against the repository's fetched tags."""
import argparse
import re
import subprocess
import sys

VERSION = re.compile(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\Z')


def git(*args):
    return subprocess.check_output(['git', *args], text=True).strip()


def parse_version(value):
    match = VERSION.fullmatch(value)
    return tuple(map(int, match.groups())) if match else None


def is_annotated_tag_on_head(tag):
    return (
        git('cat-file', '-t', f'refs/tags/{tag}') == 'tag'
        and git('rev-parse', f'{tag}^{{commit}}') == git('rev-parse', 'HEAD')
    )


def validate_release(version, retry):
    proposed = parse_version(version)
    if proposed is None:
        raise ValueError('The version must use MAJOR.MINOR.PATCH without leading zeros.')

    tag = f'v{version}'
    tags = git('tag', '--list').splitlines()
    if tag in tags and not (retry and is_annotated_tag_on_head(tag)):
        raise ValueError(f'Tag {tag} already exists.')

    has_newer_tag = False
    for existing in tags:
        if not existing.startswith('v') or existing == tag:
            continue
        current = parse_version(existing[1:])
        if current is not None and current >= proposed:
            if not retry:
                raise ValueError(f'Version must be newer than {existing}.')
            has_newer_tag = True
    return tag, has_newer_tag


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('version')
    parser.add_argument('--retry', action='store_true')
    parser.add_argument('--latest-flag', action='store_true')
    args = parser.parse_args()

    tag, has_newer_tag = validate_release(args.version, args.retry)
    if args.latest_flag:
        print('--latest=false' if has_newer_tag else '')
    else:
        print(tag)


if __name__ == '__main__':
    try:
        main()
    except (ValueError, subprocess.CalledProcessError) as error:
        print(f'Release version validation failed: {error}', file=sys.stderr)
        sys.exit(1)
