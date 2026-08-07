# Third-party runtime notices

Windows builds use NVIDIA DLSS Super Resolution runtime 310.7.0 downloaded
from the official [NVIDIA/DLSS release](https://github.com/NVIDIA/DLSS/releases/tag/v310.7.0).
The build script verifies the runtime SHA-256 before including it in a player.

Use and distribution of the NVIDIA runtime are governed by the
[NVIDIA RTX SDKs License](https://github.com/NVIDIA/DLSS/blob/main/LICENSE.txt).
The build copies that license next to the Windows executable. The license also
requires notification to NVIDIA before a commercial release of an application
that incorporates DLSS.
