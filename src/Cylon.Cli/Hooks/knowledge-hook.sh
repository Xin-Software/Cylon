#!/bin/sh
set -eu
cli=$(git config --local --get cylon.knowledgeHookCli)
exec dotnet "$cli" knowledge hook "${0##*/}"
