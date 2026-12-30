# Commissioning and timing

Use an isolated test setup first. Work on a trusted laboratory network. The legacy transports and binary file readers assume trusted peers. Do not expose Atticus to the public internet.

## Timing contract

- Assign one reserved, initially low NI digital line to one ARTIQ TTL input. Verify common ground, levels, polarity and the physical direction of the entire DIO bank. The input device name alone does not configure the bank.
- The first enabled NI step is reserved for Dwell. Later steps may assign groups A, B, A. Each rising edge advances one entry in a precomputed plan. Missing, extra or mistimed edges can abort a run. A physical edge contains no group ID.
- The Core is armed before NI starts. During the shot, rising-edge sensitivity stays enabled. The kernel uses timestamp_mu and schedules ordinary DMA at the edge timestamp plus offset minus any staging lead. It does not wait for a Windows callback at the edge. An offset is not a measured RF latency.
- Allow at least 5 µs of DMA scheduling margin plus any DDS staging time. Values under 10 µs are experimental. Some DD templates require at least 100 µs and dedicated configurations. Each ordinary group plus offset must fit its NI step. Keep the NI trigger shorter than its step.
- AD9910 channels on one Urukul share Profile and IO_UPDATE. The planner reserves Profile 7 for idle. Check the combined profile and 1024-word RAM budgets across all groups. Clock, firmware and driver assumptions are validated only for supported configurations. A common frequency reference alone does not guarantee optical phase.
- Check trigger, TTL marker and RF envelope on the same acquisition. Repeat with different waveforms, retuning, lists and loops. Test Stop, missing trigger and subsequent restart with isolated loads. A successful DONE message does not measure the physical waveform.

## Output ownership

Override in live mode resets the Core, interrupts TTL and RF and zeros configured Zotino outputs. Confirm exclusive use. Unchecking a channel restores a confirmed static baseline where available, otherwise off. Release All shuts outputs off. A held manual Dwell or Output Now must be released before starting a new run.

Canceling the initial close prompt leaves the session running. Normal exit awaits release of the live session and held Output Now. If communication fails, verify actual levels before retrying. Process termination and loss of power or connectivity are not safe shutdown mechanisms. Use independent interlocks.

## Validation boundary

Development checks include virtual RTIO playback, offline kernel compilation, simulated NI runs, list and cancellation paths, calibration and GUI checks. The public client was rebuilt from the included sources and tested with a mock server and mock runner. No hardware is certified by this release. The external ARTIQ compiler, NI drivers and site-specific test data are not included.
