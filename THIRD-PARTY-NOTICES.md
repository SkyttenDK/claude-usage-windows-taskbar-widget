# Third-party notices

## Upstream: claude-usage-windows-taskbar-widget

This project is a fork of https://github.com/Zrnik/claude-usage-windows-taskbar-widget. The
taskbar placement, auto-hide and fullscreen logic, `TopMostEnforcer` and the context menu window
are adapted from it. Its MIT license is in [LICENSE](LICENSE).

## codenotch

The Antigravity (`agy`) approach follows codenotch's Windows port
(https://github.com/vinzdg/codenotch, `windows/README.md` and
`windows/codenotch/src/agy_cli.rs`): the `agy --sandbox --print-timeout 30s --print /usage`
command, the `AGY_CLI_DISABLE_AUTO_UPDATE=true` environment variable, the Job Object clean-up,
terminal output sanitising and the tolerant row parser. The C# here is a new implementation, not
a copy, but the notice is kept because the approach follows that code closely. The repository
root names the copyright holder as "Vinz"; the `windows/LICENSE` file reads as below.

```
MIT License

Copyright (c) 2026 Im-Midi (NG) and contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
