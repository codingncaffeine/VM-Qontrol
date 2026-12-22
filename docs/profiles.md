# Guest profiles and the QEMU command line

VM Qontrol builds each machine's QEMU command with quickemu 4.9.9's rules, so a machine behaves as it would under
quickemu: the same CPU model and flags per guest (Hyper-V enlightenments for Windows, the macOS CPU and SMC setup),
the same chipset, display adapter, sound card, network adapter, USB controllers and firmware.

The test suite holds this to quickemu itself. `tools/record-oracle.sh` runs the real quickemu on 20 reference
configurations (every guest family and the main options) with a stand-in QEMU that only records its arguments, and
`QuickemuParityTests` requires the same command, argument for argument, from VM Qontrol for the same host.

## Where VM Qontrol differs on purpose

| What | quickemu | VM Qontrol | Why |
|------|----------|------------|-----|
| Machine control | Human monitor on a socket | `-monitor none` and QMP on a socket | QMP is QEMU's machine interface: power, media, USB, snapshots and events without parsing text. |
| Sockets and process id | Beside the disk | The user's runtime folder (`$XDG_RUNTIME_DIR/vmqontrol/<id>`) | A socket path may not exceed 107 bytes, and machine folders on long paths would break. |
| Serial port | Socket beside the disk, or off for Windows and macOS | Socket in the runtime folder, same on/off rule | Same reason; it feeds the console tab. |
| Display backend | GTK window by default | SPICE and an external viewer by default | One viewer for every machine, with clipboard, USB redirection and resizing. |
| 3D acceleration | On unless `glxinfo` reports an old GPU | On when the host has a GPU render node | Without a render node QEMU cannot start with GL at all. |
| Headless launch | Not offered | No screen, no SPICE, `-audiodev none` | Background work and every test run, which must never make a sound. |
| Imported machines | — | Read in place, never written | A quickemu machine keeps working with quickemu. |
| Windows 11 Secure Boot | Off (`secureboot="off"`) | On for new Windows 11 machines when the host has a Secure Boot firmware build | Setup on current Windows 11 discs (build 26300) stops with "The PC must support Secure Boot"; the LabConfig bypass no longer gets past it. Imported machines keep their setting. |
| USB devices at power on | `usb-host` with no id | The same device with `id=usbauto-VENDOR-PRODUCT` | The id lets the USB panel see the rule in the running machine and take it out live. |
| Controller for handed-over USB devices | Only when `usb_devices` is set | Always on VM Qontrol's own machines (`qemu-xhci,id=hostpass`) | Devices connected while running go on it: a USB 2 (EHCI) bus refuses the full-speed mice, keyboards and receivers most people pass, and QEMU then resets them over and over. Imported quickemu machines keep quickemu's line. |
| Firmware flash "secure" | `-global driver=cfi.pflash01,property=secure,value=on` on every UEFI machine | Only when SMM is on (Windows, FreeDOS, Linux with Secure Boot) | A secure flash takes writes only from SMM. With SMM off (macOS, Linux and BSD without Secure Boot) it refused every NVRAM write: the startup disk and the macOS installer's own state were lost at each restart, so an install fell back to Recovery, and Linux boot entries vanished. Measured: the variables file never changed with it, and changed at once without it. |
| Firmware of a new machine | UEFI unless the configuration says `boot="legacy"` | Recommended by system and by this computer, with the reason shown: BIOS for Windows 7 and older and for a 32-bit Windows disc, UEFI with Secure Boot and a TPM for Windows 11, UEFI only for Bazzite, UEFI otherwise when the firmware package is installed (else BIOS) | Windows 7 was made for BIOS computers, older Windows has no UEFI loader, and the 64-bit UEFI firmware cannot start a 32-bit Windows. The other kind stays selectable, with a warning that says what goes wrong. |
| Disk and network of a Windows older than 10 | VirtIO disk and VirtIO network for every Windows | A SATA disk and an Intel e1000 adapter (Realtek 8139 below Vista), and no VirtIO driver disc | Windows Setup stops with "could not apply the answer file's DiskConfiguration setting" when it has no driver for the disk. Current VirtIO drivers and the guest tools installer need Windows 10 or newer; every Windows since Vista carries the SATA and Intel drivers itself. |
| System disk of a BIOS Windows machine | `ide-hd` with no place named: QEMU puts it behind the installer discs, and it moves forward once they are taken out | The first IDE place (`bus=ide.0,unit=0`) from the first power on; the installer and answer discs go behind it | Windows 7 meets a disk that moved with "You must restart your computer to apply these changes" at its first desktop. An installed machine's disk is in the first place already, so nothing changes for machines that exist. |
| Hand-over USB controller for Windows 7 and older | `qemu-xhci` | The ICH9 USB 2 controller with its three USB 1 companions (`ich9-usb-ehci1` + `ich9-usb-uhci1..3`), under the same bus name | Windows 7 has no USB 3 driver, so the xHCI controller was an unknown device that took nothing. The set takes every speed and Windows has drivers for both parts. |
| Memory warning for Windows | Below 4 GB for every Windows | Below 4 GB for Windows 10 and 11, below 2 GB for Windows 7 and 8, none for older | The older systems' own requirements are lower. |

## Known quickemu behavior kept for parity

- An odd number of cores on an SMT host loses one (5 cores → 2 cores × 2 threads). Kept so an imported machine
  starts with the same topology; new VM Qontrol machines will offer even counts.
- The installer disc is attached only while the system disk is unused (smaller than 1.5 MB), as quickemu decides.
- Firmware discovery takes the last matching pair in quickemu's list. Alpine's `/usr/share/OVMF/OVMF_CODE.fd` is
  included; Alpine has no Secure Boot build.
