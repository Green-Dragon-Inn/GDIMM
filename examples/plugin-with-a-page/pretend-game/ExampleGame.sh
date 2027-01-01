#!/bin/sh
# stands in for a game: writes down how it was started, and ends
echo "arguments: $*  EXAMPLE_ROOM=$EXAMPLE_ROOM" > "$(dirname "$0")/last-start.txt"
