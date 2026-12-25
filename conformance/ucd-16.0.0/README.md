# Unicode 16.0.0 data files (errata G164)

These files are copied unchanged from the Unicode Character Database. They are **not** dedicated to the
public domain under CC0, as the rest of this repository is: they are © Unicode, Inc., and are used under
the Unicode License v3, whose text is in `LICENSE-UNICODE.txt` here.

| file | from | sha256 |
|---|---|---|
| `DerivedAge.txt` | https://www.unicode.org/Public/16.0.0/ucd/DerivedAge.txt | `60caa81b99a4dfb0bc5d38440d323073e3f356f46f9ca7869da848cd0715408b` |
| `NormalizationTest.txt` | https://www.unicode.org/Public/16.0.0/ucd/NormalizationTest.txt | `d811971453e7075e1ad56fb1b301eece5aa80757b81f6156e74a1bfb3ae5ceb1` |
| `LICENSE-UNICODE.txt` | https://www.unicode.org/license.txt | `e7a93b009565cfce55919a381437ac4db883e9da2126fa28b91d12732bc53d96` |

`DerivedAge.txt` is the input of `tools/unicode/generate.py` (with `UnicodeData.txt`, which is fetched
by digest and not committed) and the second source the table tests read. `NormalizationTest.txt` is run
by the C# and the Rust normalizers.

This directory is not a vector family: `conformance/index.json` lists it so that no runner counts it.
