# -*- coding: utf-8 -*-
"""Download Microsoft.Web.WebView2 SDK from the official NuGet feed into tools/sdk/.

We do NOT commit Microsoft's .nupkg or DLLs into git. Run this once before building
(build.py also calls it automatically when SDK files are missing).

Only Python's standard library is required (no pip installs, no nuget.exe needed).
"""
import os
import sys
import urllib.request
import zipfile

WEBVIEW2_VERSION = os.environ.get("WEBVIEW2_SDK_VERSION", "1.0.4443.33")
NUGET_URL = f"https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/{WEBVIEW2_VERSION}"

TOOLS_DIR = os.path.dirname(os.path.abspath(__file__))
SDK_DIR = os.path.join(TOOLS_DIR, "sdk")
CACHE_DIR = os.path.join(TOOLS_DIR, ".nuget_cache")


def has_sdk():
    return all([
        os.path.isfile(os.path.join(SDK_DIR, "lib", "Microsoft.Web.WebView2.Core.dll")),
        os.path.isfile(os.path.join(SDK_DIR, "lib", "Microsoft.Web.WebView2.WinForms.dll")),
        os.path.isfile(os.path.join(SDK_DIR, "native", "WebView2Loader.dll")),
    ])


def main():
    if has_sdk():
        print(f"WebView2 SDK already present in {SDK_DIR}")
        return

    os.makedirs(CACHE_DIR, exist_ok=True)
    nupkg = os.path.join(CACHE_DIR, f"microsoft.web.webview2.{WEBVIEW2_VERSION}.nupkg")
    if not os.path.isfile(nupkg):
        print(f"Downloading WebView2 SDK {WEBVIEW2_VERSION} from nuget.org ...")
        try:
            with urllib.request.urlopen(NUGET_URL, timeout=90) as resp:
                data = resp.read()
            tmp = nupkg + ".tmp"
            with open(tmp, "wb") as f:
                f.write(data)
            os.replace(tmp, nupkg)
        except Exception as e:
            raise SystemExit(
                "Download failed: " + str(e) + "\n"
                "Check your network connection, or download the package manually from\n"
                f"  {NUGET_URL}\n"
                f"and save it as:\n  {nupkg}\nthen run this script again."
            )

    members = {
        "lib/net462/Microsoft.Web.WebView2.Core.dll": os.path.join("lib", "Microsoft.Web.WebView2.Core.dll"),
        "lib/net462/Microsoft.Web.WebView2.WinForms.dll": os.path.join("lib", "Microsoft.Web.WebView2.WinForms.dll"),
        "runtimes/win-x64/native/WebView2Loader.dll": os.path.join("native", "WebView2Loader.dll"),
        "LICENSE.txt": os.path.join("LICENSE.txt"),
    }

    with zipfile.ZipFile(nupkg, "r") as z:
        names = set(z.namelist())
        for arc, dest_rel in members.items():
            if arc not in names:
                raise SystemExit(f"Package {nupkg} missing expected entry: {arc}")
            dest = os.path.join(SDK_DIR, dest_rel)
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            with z.open(arc) as src, open(dest, "wb") as dst:
                dst.write(src.read())
            print("Extracted ->", dest)

    print("WebView2 SDK ready.")


if __name__ == "__main__":
    main()
