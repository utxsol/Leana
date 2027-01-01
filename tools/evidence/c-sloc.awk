# Prints the non-comment source line count of one C file: the lines that hold anything besides
# white space and comments. C joins backslash-newline pairs before it recognizes comments, so a
# trailing backslash also continues a line comment; quotes and comment markers inside a literal
# stay text. Block comments may contain lines that look like their terminator; a leading asterisk
# in one is not treated specially. Code before and after a block comment is counted as well.
#
# usage: awk -f c-sloc.awk <file.c>
#
# State is "code", "block", "line", a single quote or a double quote. AWK's records have already
# lost their newlines, so look for a trailing backslash to decide where the logical line ends.
BEGIN { state = "code" }

{
    counted = 0
    length_of_line = length($0)
    for (at = 1; at <= length_of_line; at++) {
        character = substr($0, at, 1)
        pair = substr($0, at, 2)
        if (state == "block") {
            if (pair == "*/") { state = "code"; at++ }
        } else if (state == "line") {
            break
        } else if (state != "code") {
            counted = 1
            if (character == "\\") at++
            else if (character == state) state = "code"
        } else if (pair == "/*") {
            state = "block"
            at++
        } else if (pair == "//") {
            state = "line"
            break
        } else if (character !~ /[[:space:]]/) {
            counted = 1
            if (character == "\"" || character == "'") state = character
        }
    }
    if (state != "block" && $0 !~ /\\$/) state = "code"
    total += counted
}

END { print total + 0 }
