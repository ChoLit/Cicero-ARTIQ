Cicero - ARTIQ 1.32.0-rc.2 | 2026-12-30

Original software by Aviv Keshet, https://github.com/akeshet/Cicero-Word-Generator
Original publication by Aviv Keshet and Wolfgang Ketterle, https://doi.org/10.1063/1.4773536
Independent derivative maintained by ChoLit, based on Cicero-FastRepeat v4.2.0-rc.1.

- Named ARTIQ groups on the Cicero timeline, NI rising-edge scheduling, resident DMA and DDS RAM.
- Channel-specific DDS assignment, waveform templates, optical calibration and variable-driven scans.
- Use reserved zero words for idle RAM profiles. Transfer changed lanes on compatible updates.
- Track retunes in the DMA fragment that uses them. Reuse identical preflight inputs within a list.
- First live Override still requires confirmation. Normal close releases owned live sessions and held Output Now after the save prompt. Check outputs if release fails.
- New client title and sunglasses icon. The public client logs to files without bundling third-party database or device drivers.

This is a release candidate. Offline simulation and compilation cannot certify physical outputs, reaction times or phase coherence. See docs/Commissioning.md before connecting.
