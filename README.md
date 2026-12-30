# Cicero - ARTIQ

<img src="WordGenerator/Resources/CiceroArtiq.png" align="right" width="104" alt="Cicero with sunglasses">

**Original Cicero software by [Aviv Keshet](https://github.com/akeshet).** This independent derivative of [Cicero Word Generator](https://github.com/akeshet/Cicero-Word-Generator) builds on [ChoLit/Cicero-FastRepeat](https://github.com/ChoLit/Cicero-FastRepeat) v4.2.0-rc.1. It is maintained separately by ChoLit. This is not an official upstream or M-Labs release.

**1.32.0-rc.2** · Windows x86 client · .NET Framework 4.8 · [中文使用说明](docs/zh-CN.md) · [Release notes](ReleaseNotes.txt)

Cicero schedules the experiment on a main timeline. An assigned step emits a rising edge on a reserved NI digital output. The ARTIQ Core timestamps the edge and plays the next preloaded group. Each group can contain short TTL pulses, DDS envelopes, phase changes and analog operations with its own timing.

## Start offline

1. [Download the repository ZIP](https://github.com/ChoLit/Cicero-ARTIQ/archive/refs/heads/main.zip) and extract the whole archive into a writable directory. The portable client is in [ReleaseBuilds/Cicero](ReleaseBuilds/Cicero). Start **Cicero - ARTIQ.exe** with its DLLs and configuration file beside it. The internal assembly name remains WordGenerator.
2. Read [Safety and commissioning](docs/Commissioning.md). Use only trusted files. Legacy .set and .seq files use binary deserialization. Do not load files from an untrusted source.
3. Open **ARTIQ Hardware Configuration**. Import a trusted device_db.py or use the device wizard. Check the Core address, direction of each DIO bank, clock configuration, DDS amplitude limits and attenuation. Add only the logical channels you use.
4. In **ARTIQ → Sequence**, define a named group and add steps. Assign each DDS row a constant or a waveform. Use **DDS Waveform** for reusable shapes and **Preview only** in Override for offline edits. The first live Override resets the Core and can clear other outputs.
5. Save matching copies of the settings and sequence. Older clients may discard ARTIQ extensions when saving. Use **Check shot** and **Check list** before a live run.

No laboratory settings, device databases, sequences, credentials or recorded experimental data are distributed. A previous installation may have saved settings locally. Review those before connecting.

## Repository layout

| Directory | Purpose |
| --- | --- |
| [WordGenerator](WordGenerator) | Original WinForms editor with ARTIQ integration and kernel generation |
| [AtticusServer](AtticusServer) | NI hardware server source |
| [DataStructures](DataStructures) | Sequence and settings model |
| [CiceroRepeat](CiceroRepeat) | Repeat protocol |
| [dotmath](dotmath) | Expression evaluation |
| [ReleaseBuilds](ReleaseBuilds) | Portable client, checksums and Atticus installation notes |
| [tests](tests) | Hardware-free control and mock runner checks |

See [Build instructions](docs/Build.md) and [commissioning limits](docs/Commissioning.md). ARTIQ and hardware drivers are installed separately.

## Cite the original work

Aviv Keshet and Wolfgang Ketterle, “A distributed, graphical user interface based, computer control system for atomic physics experiments,” *Review of Scientific Instruments* **84**, 015105 (2013). [DOI 10.1063/1.4773536](https://doi.org/10.1063/1.4773536).

Original copyright © 2008 Aviv Keshet. Distributed under [GPL-3.0-or-later](LICENSE). See [NOTICE.txt](NOTICE.txt) for the original copyright and .Math notices. The ARTIQ integration uses the [ARTIQ platform](https://m-labs.hk/artiq/) developed by M-Labs and contributors. The sunglasses icon is an AI-assisted adaptation of the original Cicero portrait.

