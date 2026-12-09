# Developer mode and the QEMU gdbstub

XGrid can start the native core with QEMU's **gdbstub**. It is a development
tool for homebrew XBEs and for inspecting a running title. It is **off by
default** and listens on **loopback only** unless remote access is enabled.

## Enable it

Open **Settings → Developer**:

- **Enable the QEMU gdbstub** opens the stub for the next power-on.
- **Port** defaults to `1234`.
- **Start the guest paused and wait for a debugger** passes QEMU's `-S`.
- **Allow remote debuggers** binds `0.0.0.0` instead of `127.0.0.1`.

Save the settings and power on. Headless runs accept:

```powershell
XGrid.exe --headless --gdb --gdb-port 1234 --gdb-wait --seconds 60 `
  --screenshot shot.png --disc "D:\Games\Halo.iso"
```

## Connect with gdb

```text
gdb
(gdb) set architecture i386
(gdb) target remote 127.0.0.1:1234
(gdb) info registers
(gdb) continue
(gdb) detach
```

At reset the stub reports `eip=0xfff0` and `cs=0xf000`. A breakpoint at
`*0xfffffff0` stops at the reset vector; `detach` leaves the guest running.
`Ctrl+C` stops the guest and `continue` resumes it.

The gdbstub stops the guest CPU, not the shell. Pause/step, save-state and
screenshot controls use the separate control channel and remain available while
the debugger is attached, including a save state requested while gdb has the
guest stopped. The Developer page shows whether the port is listening and
whether a debugger is attached.

## Symbols

An XBE is not an ELF. XBE section headers store absolute virtual addresses; the
runtime address is the section's `VirtualAddress`, not the image base plus that
value again.

Open **Settings → Developer → XBE symbols**, choose the XBE and the matching
symbol file, and select **Build gdb script**. XGrid reads the section table and
generates:

```text
set architecture i386
target remote 127.0.0.1:1234
add-symbol-file "C:/build/app.elf" 0x00011000
```

The address after `add-symbol-file` is the executable section's runtime address,
not a file offset. Copy the script into a file and run `gdb -x symbols.gdb`, or
paste the commands into an existing session.

## Ghidra and IDA

Connect a gdb session to `127.0.0.1:1234` with the 32-bit x86 architecture.
Ghidra's gdb connector and IDA's Remote GDB debugger both work with the same
`-S`/continue/detach flow.

## Security

The stub has no authentication and can read and write guest memory. It is
loopback-only by default. **Allow remote debuggers** (`--gdb-remote`) exposes it
to the local network; use it only on a trusted network.
