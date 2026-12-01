#!/usr/bin/env python3
"""Validate a planned release version against the repository's fetched tags."""
import argparse
import re
import subprocess
import sys

VERSION = re.compile(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\Z')


def git(*args):
    return subprocess.check_output(['git', *args], text=True).strip()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('version')
    parser.add_argument('--retry', action='store_true')
    parser.add_argument('--latest-flag', action='store_true')
    args = parser.parse_args()
    match = VERSION.fullmatch(args.version)
    if not match:
        raise ValueError('The version must use MAJOR.MINOR.PATCH without leading zeros.')
    proposed = tuple(map(int, match.groups()))
    tag = f'v{args.version}'
    tags = git('tag', '--list').splitlines()
    if tag in tags:
        if not args.retry or git('cat-file', '-t', f'refs/tags/{tag}') != 'tag' or git('rev-parse', f'{tag}^{{commit}}') != git('rev-parse', 'HEAD'):
            raise ValueError(f'Tag {tag} already exists.')
    newer = False
    for existing in tags:
        existing_match = VERSION.fullmatch(existing[1:]) if existing.startswith('v') else None
        if existing_match and existing != tag and tuple(map(int, existing_match.groups())) >= proposed:
            newer = True
            if not args.retry:
                raise ValueError(f'Version must be newer than {existing}.')
    print('--latest=false' if newer and args.latest_flag else ('' if args.latest_flag else tag))


if __name__ == '__main__':
    try:
        main()
    except (ValueError, subprocess.CalledProcessError) as error:
        print(f'Release version validation failed: {error}', file=sys.stderr)
        sys.exit(1)
