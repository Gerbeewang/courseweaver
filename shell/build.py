# -*- coding: utf-8 -*-
"""Build courseweaver.exe on Windows (stdlib-only Python, no Visual Studio, no npm install).

Usage:
    python shell/build.py              # build + syntax gates + runtime smoke test
    python shell/build.py --no-smoke   # build only, skip launching EXE smoke check

Prerequisites:
    - Windows 10/11 with .NET Framework 4.x (csc.exe ships with Windows)
    - Python 3 (standard library only)
    - Node.js (used for JS syntax checks and the MCP server)
    - WebView2 SDK (auto-downloaded from nuget.org via tools/setup_sdk.py if missing)
    - Microsoft Edge / WebView2 Runtime (preinstalled on Windows 11)
"""
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
APP_DIR = os.path.join(ROOT, "src", "app")
SDK_DIR = os.path.join(ROOT, "tools", "sdk")
BUILD_DIR = os.path.join(ROOT, "build")
OUT_DIR = os.path.join(ROOT, "release")
OUT_EXE = os.path.join(OUT_DIR, "courseweaver.exe")
MCP_SRC = os.path.join(ROOT, "mcp", "courseware_workbench_mcp.js")

CSC_CANDIDATES = [
    r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    r"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe",
]
SDK_BIN = r"C:\Program Files (x86)\Windows Kits\10\bin"

JS_MODULES = (
    "wb_core.js", "wb_annotations.js", "wb_ui.js", "wb_loop.js", "wb_mcp_client.js",
    "wb_markup.js", "wb_ps_tools.js", "wb_format_tool.js", "wb_tool_arbiter.js",
    "wb_recent.js", "wb_pro_suite.js", "wb_diff_review.js", "wb_locate_page.js",
    "wb_page_box.js", "wb_thumb_fix.js", "wb_stability.js", "wb_mcp_pro.js",
    "wb_disabled_pages.js", "wb_motion.js", "wb_settings.js", "wb_multiwindow.js",
)


def find_sdk_tool(name):
    if not os.path.isdir(SDK_BIN):
        return None
    for sub in sorted(os.listdir(SDK_BIN), reverse=True):
        candidate = os.path.join(SDK_BIN, sub, "x64", name)
        if os.path.exists(candidate):
            return candidate
    return None


def ensure_sdk():
    core_dll = os.path.join(SDK_DIR, "lib", "Microsoft.Web.WebView2.Core.dll")
    if not os.path.isfile(core_dll):
        subprocess.check_call([sys.executable, "-I", os.path.join(ROOT, "tools", "setup_sdk.py")], cwd=ROOT)


def run_syntax_gates():
    if not os.path.isfile(MCP_SRC):
        raise SystemExit("MCP server script missing: " + MCP_SRC)
    subprocess.check_call(["node", "--check", MCP_SRC], cwd=ROOT)

    for js_name in JS_MODULES:
        js_path = os.path.join(APP_DIR, js_name)
        if not os.path.isfile(js_path):
            raise SystemExit("Missing JS module: " + js_path)
        with open(js_path, encoding="utf-8") as f:
            content = f.read()
        if len(content) < 1000:
            raise SystemExit("FATAL: JS module suspiciously empty: " + js_name)
        subprocess.check_call(["node", "--check", js_path], cwd=ROOT)

    html_text = open(os.path.join(BUILD_DIR, "app.html"), encoding="utf-8").read()
    scripts = [
        m.group(1)
        for m in re.finditer(r"<script(?![^>]*application/json)[^>]*>([\s\S]*?)</script>", html_text)
        if len(m.group(1).strip()) > 100
    ]
    for sc_code in scripts:
        fd, tmp_js = tempfile.mkstemp(suffix=".js")
        os.close(fd)
        try:
            with open(tmp_js, "w", encoding="utf-8") as f:
                f.write(sc_code)
            chk = subprocess.run(["node", "--check", tmp_js], capture_output=True)
            if chk.returncode != 0:
                raise SystemExit(
                    "FATAL: assembled app.html script failed node --check\n"
                    + chk.stderr.decode("utf-8", "replace")[:1200]
                )
        finally:
            try: os.remove(tmp_js)
            except Exception: pass
    print(f"Syntax gates passed ({len(JS_MODULES)} modules + assembled script + MCP server).")


def main():
    no_smoke = "--no-smoke" in sys.argv
    ensure_sdk()
    os.makedirs(OUT_DIR, exist_ok=True)
    os.makedirs(BUILD_DIR, exist_ok=True)

    subprocess.check_call([sys.executable, "-I", os.path.join(HERE, "prepare_assets.py")], cwd=ROOT)
    run_syntax_gates()

    csc = next((p for p in CSC_CANDIDATES if os.path.exists(p)), None)
    if not csc:
        raise SystemExit("csc.exe not found. .NET Framework 4.x is required on Windows.")

    extra = []
    rc = find_sdk_tool("rc.exe")
    mt = find_sdk_tool("mt.exe")
    has_res = False
    if rc:
        # version.txt references "app.ico" and "app.manifest"; pass /i so rc.exe finds them in shell/ and build/
        res = subprocess.run(
            [rc, "/nologo", "/i", HERE, "/i", BUILD_DIR, "/fo", os.path.join(BUILD_DIR, "version.res"), os.path.join(HERE, "version.txt")],
            cwd=BUILD_DIR,
        )
        if res.returncode == 0 and os.path.exists(os.path.join(BUILD_DIR, "version.res")):
            extra.append("-win32res:" + os.path.join(BUILD_DIR, "version.res"))
            has_res = True
        else:
            raise SystemExit("FATAL: rc.exe failed to compile version.res (check version.txt icon/manifest paths)")

    sdk_lib = os.path.join(SDK_DIR, "lib")
    sdk_native = os.path.join(SDK_DIR, "native")

    cmd = [
        csc, "-nologo", "-target:winexe", "-platform:x64", "-optimize+",
        "-out:" + OUT_EXE,
    ]
    if not has_res:
        cmd += [
            "-win32manifest:" + os.path.join(HERE, "app.manifest"),
            "-win32icon:" + os.path.join(BUILD_DIR, "app.ico"),
        ]
    cmd += [
        "-reference:" + os.path.join(sdk_lib, "Microsoft.Web.WebView2.Core.dll"),
        "-reference:" + os.path.join(sdk_lib, "Microsoft.Web.WebView2.WinForms.dll"),
        "-reference:System.dll",
        "-reference:System.Core.dll",
        "-reference:System.Drawing.dll",
        "-reference:System.Windows.Forms.dll",
        "-reference:System.Web.Extensions.dll",
        "-resource:" + os.path.join(sdk_lib, "Microsoft.Web.WebView2.Core.dll") + ",EditWorkbench.lib.Microsoft.Web.WebView2.Core.dll",
        "-resource:" + os.path.join(sdk_lib, "Microsoft.Web.WebView2.WinForms.dll") + ",EditWorkbench.lib.Microsoft.Web.WebView2.WinForms.dll",
        "-resource:" + os.path.join(sdk_native, "WebView2Loader.dll") + ",EditWorkbench.native.WebView2Loader.dll",
        "-resource:" + os.path.join(BUILD_DIR, "app.html") + ",EditWorkbench.web.app.html",
        "-resource:" + os.path.join(BUILD_DIR, "app.ico") + ",EditWorkbench.web.app.ico",
        "-resource:" + MCP_SRC + ",EditWorkbench.mcp.courseware_workbench_mcp.js",
    ] + extra + [os.path.join(HERE, "Program.cs")]

    if os.path.exists(OUT_EXE):
        try:
            with open(OUT_EXE, "ab"):
                pass
        except PermissionError:
            old_bak = OUT_EXE + ".prev_" + str(int(__import__("time").time())) + ".bak"
            os.rename(OUT_EXE, old_bak)
            print("Old running exe moved to:", old_bak)

    subprocess.check_call(cmd, cwd=BUILD_DIR)

    if has_res and mt:
        subprocess.check_call(
            [mt, "-nologo", "-manifest", os.path.join(HERE, "app.manifest"), "-outputresource:" + OUT_EXE + ";#1"],
            cwd=BUILD_DIR,
        )

    os.makedirs(os.path.join(OUT_DIR, "mcp"), exist_ok=True)
    shutil.copy2(MCP_SRC, os.path.join(OUT_DIR, "mcp", "courseware_workbench_mcp.js"))

    if not no_smoke:
        subprocess.check_call([sys.executable, "-I", os.path.join(HERE, "smoke_gate.py"), OUT_EXE], cwd=ROOT)
    print(f"Build OK -> {OUT_EXE} ({os.path.getsize(OUT_EXE) / 1024:.1f} KB)")


if __name__ == "__main__":
    main()
