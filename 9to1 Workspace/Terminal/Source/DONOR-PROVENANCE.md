# Terminal emulation donor

Upstream https://github.com/neovim/libvterm (`nvim`) and controlled fork https://github.com/CroakyJake12/libvterm are both pinned to `934bc2fbf21800ac3458a499df8820ca5fb45fd3` (selected 2026-09-24 UTC). Actual unmodified source is in `Source/libvterm/`, with MIT `LICENSE` retained. The donor is unmodified. The 9to1 adapter lives in `../Native/terminal.c`. ConPTY and the OS PTY interfaces are platform capabilities.

From the repository root, run `git submodule update --init -- "9to1 Workspace/Terminal/Source/libvterm"` before the first Linux x64 build. The standard guarded Desktop build compiles the shared library with the local C toolchain, checks the committed pin and unmodified source, and ships the MIT notice at `ThirdPartyNotices/libvterm/LICENSE`. Publication checks the copied library against the build. An update changes the gitlink and PIN together after licence, ABI, keyboard and native desktop review. Do not replace an installed binary.
