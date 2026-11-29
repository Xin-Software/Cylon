#!/bin/sh
set -eu
cli=$(git config --local --get cylon.knowledgeHookCli)
case "$cli" in
  *.dll) exec dotnet "$cli" knowledge hook "${0##*/}" ;;
  *) exec "$cli" knowledge hook "${0##*/}" ;;
esac
