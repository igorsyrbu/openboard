#!/bin/zsh
# The Mac app's build lives in mac/build.sh; this keeps ./build.sh working from the repo root.
exec "${0:A:h}/mac/build.sh" "$@"
