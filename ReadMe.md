# Thetis PY2ECM for Hermes Lite 2 / HL2+

Modified by PY2ECM on 2026-12-31 for the v2.10.4.3 Beta 1 release.

Thetis PY2ECM v2.10.4.3 Beta 1 is a Windows x64 release based on MI0BOT's Thetis HL2 work and OpenHPSDR Thetis. This is a PY2ECM modification, not an official MI0BOT or upstream release.

Download the MSI, portable ZIP, and SHA-256 checksums from the [v2.10.4.3 Beta 1 revision 1 release](https://github.com/ericcamerato/OpenHPSDR-Thetis-PY2ECM/releases/tag/py2ecm-v2.10.4.3-beta1-r1). VST3 hosting is **experimental**; the core receiver and transmitter do not require any VST plug-ins.

Compared with v2.10.4.2, this beta permits discovered Clarity classes in the RX and TX VST3 racks without a special launcher parameter or fixed class-ID list. Failed loads show a copyable diagnostic with the effect name, class ID and preflight or native error. Isolated preflight, crash recovery, and TX confirmation remain in place. Clarity Vx Stereo RX worked on one tester's system; the other variants and TX compatibility vary and are not guaranteed. This beta does **not** add independent RSP/RTL Diversity or Lextel integration.

This release includes WDSP 2.2.0 with NR5/NR6 and NR7 (DeepFilterNet3), PureSignal 3, the optional neural CW receive decoder, display and CPU-efficiency improvements, and a fix for Hermes Lite 2 receive/transmit operation with one or two DDCs. The DDC fix was tested at 384 kHz in both RX and TX; other combinations require independent validation.

WDSP 2.2.0 Auto Null is available in the Diversity window for two synchronous DDCs from the same radio. Enable Diversity, select the combined RX1+RX2 source, then choose Auto Null; right-click for estimator settings. It remains experimental and is not intended for independent USB receivers or mismatched clocks.

The experimental RX and TX VST3 racks can scan locally installed plug-ins and keep separate chains by mode. Third-party plug-ins are **not** bundled and compatibility varies; some plug-ins may fail preflight or require licensing on the user's PC. Test TX effects at low power into a dummy load, keep the rack bypassed until verified, and retain your previous installer for rollback. VST2/JSFX/AU plug-ins are not supported in this release.

In station testing, enabling CFC appeared to reduce perceived latency. This is an observation from that setup, not a quantified or guaranteed improvement for all hardware and plug-in chains.

The MSI follows MI0BOT's layout: `Program Files\OpenHPSDR\Thetis-HL2`, with `Thetis` and `Thetis-HL2` shortcuts on the Desktop and under `OpenHPSDR\Thetis` in the Start Menu. `Thetis-HL2` starts with `-dbid:HL2`. The installer includes the bundled skins and meter assets and can replace older PY2ECM Beta 1–3, v2.10.3.16 Final, and v2.10.4.2 MSI installations. Back up your settings before upgrading; it does not migrate databases from earlier custom data paths automatically.

The portable ZIP has an empty `user-data` directory for separate settings. Neither public package contains personal databases, profiles, Lextel integration, RSP/RTL diversity, or private launch scripts. Windows x64 and .NET Framework 4.8 or later are required.

Before transmitting, verify your own PA Gain, Drive, attenuation, ALC, output power, and PureSignal calibration into a suitable load, starting at low power. Other radios and configurations have not all been tested. This software is provided without warranty; retain backups and follow applicable operating limits.

Original licenses and attribution notices remain in this repository and in the distributed application. See [CREDITS.md](CREDITS.md) for project lineage and `packaging/BUILD-RELEASE.txt` for the release build procedure. This is a provenance statement, not a legal certification of every third-party component.

