"""Builds the third-party notices for the LiteRT-LM native libraries from the license files Google ships
with them: the LICENSE and the licenses folder of the C API zip (litert_lm_c_api-<version>.zip), when the
release carries one, plus the LICENSE and every component license in the third_party_licenses.bundle of
the ios-arm64 slice of the official CLiteRTLM.xcframework.

The zip holds the Linux, Windows, Android and macOS libraries, and its licenses folder lists their
components (one licenses/<component>.html per component, among them Dawn, SPIRV-Tools and the Vulkan
headers, which the iOS framework does not link). With the zip, the notices are the zip's list plus each
component or license text that only the framework's bundle has. Without it, they are the bundle's list.

The bundle holds one <component>_LICENSE.html per component up to LiteRT-LM v0.18, and an
oss_licenses.zip with one <component>.html per component from v0.19 on. That archive can list a
component twice with different texts (two versions of one package): each distinct text is reproduced.

native-release.yml uses it when the upstream release carries no THIRD_PARTY_NOTICES.txt asset (LiteRT-LM
v0.17.0 onward). The v0.16.0 notices asset was itself built from the Apple frameworks and covered every
platform's binaries, so for a release without the C API zip the framework's own bundle is the closest
upstream source.

The v0.20.0 and v0.20.1 bundles have no Dawn entry, while the win-x64, linux-x64, linux-arm64 and osx-arm64 libraries link
Dawn (WebGPU, which includes Tint). When neither source lists a Dawn component (a release without the zip),
the script appends Dawn's license, copied from LICENSE in google/dawn (the BSD-3-Clause part that covers its
source files).

Usage: notices-from-xcframework.py <CLiteRTLM.xcframework.zip> <output.txt> <upstream tag> [<C API zip>]
"""
import html
import io
import re
import sys
import zipfile


DAWN_LICENSE = """// Copyright 2017-2026 The Dawn & Tint Authors
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
//
// 1. Redistributions of source code must retain the above copyright notice, this
//    list of conditions and the following disclaimer.
//
// 2. Redistributions in binary form must reproduce the above copyright notice,
//    this list of conditions and the following disclaimer in the documentation
//    and/or other materials provided with the distribution.
//
// 3. Neither the name of the copyright holder nor the names of its
//    contributors may be used to endorse or promote products derived from
//    this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
// AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
// IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
// FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
// DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
// SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
// CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
// OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
// OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE."""


def tidy(text):
    """Drops surrounding blank lines and trailing spaces but keeps the indentation of centered titles."""
    return text.strip("\n").rstrip()


def license_text(page):
    """The license text of an html page: the content of its <pre> element, or the page without its tags."""
    match = re.search(r"<pre>(.*?)</pre>", page, re.S)
    return tidy(html.unescape(match.group(1) if match else re.sub(r"<[^>]+>", "", page)))


def capi_zip_texts(path):
    """Returns {component: [distinct license texts]} from the licenses folder of the C API zip, plus its LICENSE."""
    texts = {}
    with zipfile.ZipFile(path) as z:
        for info in z.infolist():
            name = info.filename
            if not (name.startswith("licenses/") and name.endswith(".html")):
                continue
            seen = texts.setdefault(name[len("licenses/"):-len(".html")], [])
            text = license_text(z.read(info).decode("utf-8", "replace"))
            if text not in seen:
                seen.append(text)
        return texts, tidy(z.read("LICENSE").decode("utf-8"))


def component_pages(z, names, bundle):
    """Returns (component, html page) pairs from whichever layout the bundle uses."""
    pages = [(n[len(bundle):-len("_LICENSE.html")], z.read(n).decode("utf-8", "replace"))
             for n in sorted(names) if n.startswith(bundle) and n.endswith("_LICENSE.html")]
    if pages or bundle + "oss_licenses.zip" not in names:
        return pages
    texts = {}
    with zipfile.ZipFile(io.BytesIO(z.read(bundle + "oss_licenses.zip"))) as inner:
        for info in inner.infolist():
            if not info.filename.endswith(".html"):
                continue
            page = inner.read(info).decode("utf-8", "replace")
            seen = texts.setdefault(info.filename[:-len(".html")], [])
            if page not in seen:
                seen.append(page)
    for component in sorted(texts, key=str.lower):
        for i, page in enumerate(texts[component]):
            pages.append((component if i == 0 else f"{component} (text {i + 1})", page))
    return pages


src, out, tag = sys.argv[1:4]
capi_zip = sys.argv[4] if len(sys.argv) > 4 else None
with zipfile.ZipFile(src) as z:
    names = [n for n in z.namelist() if not n.startswith("__MACOSX")]
    license_path = next(n for n in names if n.endswith("/ios-arm64/CLiteRTLM.framework/LICENSE"))
    framework = license_path.rsplit("/", 1)[0]
    bundle = framework + "/third_party_licenses.bundle/"
    bundle_pages = [(component, license_text(page)) for component, page in component_pages(z, names, bundle)]
    if not bundle_pages:
        sys.exit(f"no component licenses in the third_party_licenses.bundle of {src}")
    litert_lm_license = tidy(z.read(license_path).decode("utf-8"))

# (component, license text) pairs, in the order they are written.
entries = []
if capi_zip:
    zip_texts, zip_license = capi_zip_texts(capi_zip)
    if not zip_texts:
        sys.exit(f"no licenses/<component>.html in {capi_zip}")
    if zip_license != litert_lm_license:
        sys.exit(f"the LICENSE of {capi_zip} differs from the LICENSE of the framework in {src}")
    for component in sorted(zip_texts, key=str.lower):
        for i, text in enumerate(zip_texts[component]):
            entries.append((component if i == 0 else f"{component} (text {i + 1})", text))
    # The framework's bundle adds what the zip does not have: a component under another name, or another
    # text of a component the zip lists (two versions of one package).
    known = {}
    for component, texts in zip_texts.items():
        known.setdefault(component.lower(), []).extend(texts)
    for component, text in bundle_pages:
        base = re.sub(r" \(text \d+\)$", "", component)
        texts = known.setdefault(base.lower(), [])
        if text in texts:
            continue
        texts.append(text)
        label = base if len(texts) == 1 else f"{base} (text {len(texts)})"
        entries.append((f"{label} (from the iOS framework's bundle)", text))
    zip_name = capi_zip.replace("\\", "/").rsplit("/", 1)[-1]
    source = (f"Google lists for the official libraries of LiteRT-LM {tag}: the licenses folder of\n"
              f"{zip_name} (the Linux, Windows, Android and macOS libraries) and the\n"
              "third_party_licenses.bundle of CLiteRTLM.xcframework (the iOS framework).\n")
else:
    entries = list(bundle_pages)
    source = (f"Google lists in the official CLiteRTLM.xcframework of LiteRT-LM {tag}\n"
              "(third_party_licenses.bundle). The upstream release publishes no separate notices file for its\n"
              "other prebuilt libraries. ")
if not any(component.lower().startswith("dawn") for component, _ in entries):
    entries.append(("dawn (includes Tint; added because Google's license list has no Dawn entry)", tidy(DAWN_LICENSE)))

rule = "=" * 80
parts = [
    f"{rule}\nTHIRD-PARTY SOFTWARE NOTICES AND INFORMATION\nLiteRT-LM {tag} native libraries\n{rule}\n\n"
    "This file reproduces the license of LiteRT-LM and the license of each third-party component that\n"
    f"{source}{len(entries)} third-party license texts follow the LiteRT-LM license.\n",
    f"{rule}\nLiteRT-LM\n{rule}\n\n{litert_lm_license}\n",
]
for component, text in entries:
    parts.append(f"{rule}\n{component}\n{rule}\n\n{text}\n")

with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(parts))
print(f"wrote {out}: LiteRT-LM license + {len(entries)} third-party license texts")
