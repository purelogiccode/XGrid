# Glossary

| Term | Meaning |
| --- | --- |
| **APU** | Audio Processing Unit in the MCPX chip; hosts the voice processor and DSP. |
| **AV pack** | The video output type the console reports to the guest (HDTV, composite, SCART, VGA, …). |
| **CCI** | Cerbios/Repackinator compressed Xbox disc image; single or split parts. |
| **CHD** | Compressed Hunks of Data, a compressed disc-image format. |
| **Core** | The native XGrid emulator core in `core/`, originally derived from xemu 0.8.139 and now evolving separately. |
| **DIMM** | Chihiro game-memory board; the netboot image is loaded into it. |
| **DSP** | The guest audio microcode executed by the APU. |
| **EEPROM** | 256-byte console configuration storage. |
| **Frame sink** | Shared-memory path used by headless runs to count rendered frames. The shell never presents it. |
| **HRTF** | Head-related transfer function; spatial audio filtering. |
| **In-process** | Historical hosting mode where the core library ran inside the shell process. The product now uses a separate core process and the loopback control channel. |
| **Input sink** | Shared-memory path where the shell publishes pad records and the core returns XID rumble output. |
| **ISO/XISO** | An XDVDFS disc image; optimized or full Redump. |
| **JVS** | JAMMA Video Standard; the Chihiro cabinet's control and I/O bus. |
| **Lobby** | The HTTP/WebSocket/UDP room service used for network play; the default is `lobby.purelogiccode.com`. |
| **MCPX** | The Xbox southbridge/multimedia chip; also the boot ROM. |
| **Netplay bridge** | The shell service that carries Ethernet frames between xemu's UDP tunnel and the lobby, and supplies DHCP/ARP. |
| **NV2A** | The Xbox GPU. |
| **QEMU TCG** | Tiny Code Generator, the dynamic translation CPU core used by xemu. |
| **Save state** | A QEMU/xemu snapshot of the machine stored in the HDD image or Chihiro snapshot store. |
| **Separate process** | Hosting mode where the core runs as `XGridCore.exe` beside the shell and reaches playback, save states, disc changes and memory-unit operations through the local control channel. |
| **Shell** | The XGrid Avalonia desktop application. |
| **Snapshot** | The core's stored machine state; exposed as slots 1-4 and the rotating `xgrid-session`/`xgrid-session-backup` session pair. |
| **ST.DB** | The Xbox soundtrack database under `E:\TDATA\FFFE0000\MUSIC`; pairs soundtrack and song metadata with WMA files. |
| **Surface scale** | Multiplier for the core's internal rendering resolution. |
| **System Link** | The Xbox LAN multiplayer mode; XGrid network play tunnels it between two to four instances. |
| **Title ID** | The XBE certificate identifier used to key per-title overrides, favorites and play time. |
| **XBLC** | Xbox Live Communicator, the headset; it carries no save data. |
| **XMU** | Xbox Memory Unit, an 8 MB FATX card in a controller expansion slot. |
| **XBE** | Xbox executable format. |
| **Folder game** | An extracted game folder with `default.xbe`; XGrid synthesizes its XDVDFS disc and reads the host files on demand. |
| **XDVDFS** | The Xbox disc file system used by ISO/XISO and synthesized ZArchive file trees and folder games. |
| **XGD** | Xbox Game Disc format; retail images place the game partition at an XGD offset. |
| **XISO** | See ISO/XISO. |
| **ZArchive / ZAR** | A container format; XGrid mounts entry-form archives directly and synthesizes a volume for file-tree archives. |
