# Office exchange in Write and Present

Both editors use the existing Present worker in its restricted `--work` mode. The desktop adapter mounts one selected input at a fixed read-only path. A single process owns one private LibreOfficeKit instance and disposable user profile. No office application window or user-installed Office suite is involved. The worker uses the existing length-prefixed protocol with four operations. Open returns page extents in twips. Render returns a bounded RGBA or BGRA page. Convert writes only the selected format into a temporary output directory. Quit closes the document. The caller handles cancellation, review, revision identity, history and final publication.

## Linux x64 build

Use a native Linux x64 build machine with Git, CMake, a C++20 compiler, dpkg-deb and Python 3.11 or newer. The runtime host needs bubblewrap, fontconfig and the system libraries for the TDF release. The engine has a [single unmodified upstream pin](https://github.com/LibreOffice/core/commit/5c56e20be6e87f32decd2f2b2a1193561a2fb49b) in the shared source tree. Put these three files into an input folder.

- [Corresponding source](https://download.documentfoundation.org/libreoffice/src/26.8.4/libreoffice-26.8.4.1.tar.xz)
- [Linux release](https://download.documentfoundation.org/libreoffice/stable/26.8.4/deb/x86_64/LibreOffice_26.8.4_Linux_x86-64_deb.tar.gz)
- [JSON headers from Ubuntu Noble](https://archive.ubuntu.com/ubuntu/pool/universe/n/nlohmann-json3/nlohmann-json3-dev_3.11.3-1_all.deb)

Under the repository SDK lock and memory guard, use `python3 -B eng/development/build_office_linux_x64.py --archives /absolute/input/folder`. The optional headers argument takes a pre-extracted include/LibreOfficeKit folder. The same file hashes are required. The script builds only the worker target and verifies the TDF build ID and the inventory of package files. The output under shared/obj is keyed by the maintained input hashes. Use the script's verify mode before publishing to a new directory. Never replace files in a running release.

Keep this document, the installed LICENSE, NOTICE, CREDITS and third-party materials and the JSON headers' copyright notice with the runtime. Provide the matching source and any other required corresponding source under the package terms. See [LibreOffice licensing](https://www.libreoffice.org/licenses/) and the upstream source notices. The 9to1 protocol adapter is outside the donor source.
