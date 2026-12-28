# -*- coding: utf-8 -*-
"""One-click build script for 编辑工作台.exe"""
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
OUT_DIR = os.path.join(ROOT, "release")
OUT_EXE = os.path.join(OUT_DIR, "课件工作台.exe")
CSC = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
SDK_BIN = r"C:\Program Files (x86)\Windows Kits\10\bin"


def find_tool(name):
    if not os.path.isdir(SDK_BIN):
        return None
    for sub in sorted(os.listdir(SDK_BIN), reverse=True):
        candidate = os.path.join(SDK_BIN, sub, "x64", name)
        if os.path.exists(candidate):
            return candidate
    return None


def main():
    os.makedirs(os.path.join(ROOT, "release"), exist_ok=True)
    subprocess.check_call([sys.executable, "-I", os.path.join(HERE, "prepare_assets.py")], cwd=HERE)

    extra = []
    rc = find_tool("rc.exe")
    mt = find_tool("mt.exe")
    has_res = False
    if rc:
        res = subprocess.run([rc, "/nologo", "/fo", "version.res", "version.txt"], cwd=HERE)
        if res.returncode == 0 and os.path.exists(os.path.join(HERE, "version.res")):
            extra.append("-win32res:" + os.path.join(HERE, "version.res"))
            has_res = True

    cmd = [
        CSC,
        "-nologo",
        "-target:winexe",
        "-platform:x64",
        "-optimize+",
        "-out:" + OUT_EXE,
    ]
    if not has_res:
        cmd += ["-win32manifest:app.manifest", "-win32icon:app.ico"]
    cmd += [
        "-reference:sdk/lib/Microsoft.Web.WebView2.Core.dll",
        "-reference:sdk/lib/Microsoft.Web.WebView2.WinForms.dll",
        "-reference:System.dll",
        "-reference:System.Core.dll",
        "-reference:System.Drawing.dll",
        "-reference:System.Windows.Forms.dll",
        "-reference:System.Web.Extensions.dll",
        "-resource:sdk/lib/Microsoft.Web.WebView2.Core.dll,EditWorkbench.lib.Microsoft.Web.WebView2.Core.dll",
        "-resource:sdk/lib/Microsoft.Web.WebView2.WinForms.dll,EditWorkbench.lib.Microsoft.Web.WebView2.WinForms.dll",
        "-resource:sdk/native/WebView2Loader.dll,EditWorkbench.native.WebView2Loader.dll",
        "-resource:app.html,EditWorkbench.web.app.html",
        "-resource:app.ico,EditWorkbench.web.app.ico",
        "-resource:courseware_workbench_mcp.js,EditWorkbench.mcp.courseware_workbench_mcp.js",
    ] + extra + ["Program.cs"]

    if os.path.exists(OUT_EXE):
        try:
            with open(OUT_EXE, "ab"):
                pass
        except PermissionError:
            old_bak = OUT_EXE + ".prev_" + str(int(__import__('time').time())) + ".bak"
            os.rename(OUT_EXE, old_bak)
            print("Old running exe moved to:", old_bak)
    mcp_src = os.path.join(HERE, "courseware_workbench_mcp.js")
    if os.path.exists(mcp_src):
        subprocess.check_call(["node", "--check", mcp_src], cwd=HERE)
        os.makedirs(os.path.join(OUT_DIR, "mcp"), exist_ok=True)
        import shutil as _sh
        _sh.copy2(mcp_src, os.path.join(OUT_DIR, "mcp", "courseware_workbench_mcp.js"))
    # Syntax gate: verify all JS modules parse cleanly before packaging.
    for js_name in ("wb_core.js", "wb_annotations.js", "wb_ui.js", "wb_loop.js", "wb_mcp_client.js", "wb_mcp_pro.js", "wb_markup.js", "wb_ps_tools.js", "wb_format_tool.js", "wb_tool_arbiter.js", "wb_recent.js", "wb_pro_suite.js", "wb_diff_review.js", "wb_locate_page.js", "wb_page_box.js", "wb_thumb_fix.js", "wb_stability.js", "wb_disabled_pages.js", "wb_motion.js", "wb_settings.js", "wb_multiwindow.js"):
        js_path = os.path.join(HERE, js_name)
        if os.path.exists(js_path):
            if len(open(js_path, encoding="utf-8").read()) < 1000:
                raise SystemExit("FATAL: JS module suspiciously empty: " + js_name)
            subprocess.check_call(["node", "--check", js_path], cwd=HERE)
    # FULL ASSEMBLED SCRIPT GATE: extract <script> body of app.html and run node --check so no broken HTML ever ships.
    import re as _re, tempfile as _tf
    html_text = open(os.path.join(HERE, "app.html"), encoding="utf-8").read()
    scripts = [m.group(1) for m in _re.finditer(r"<script(?![^>]*application/json)[^>]*>([\s\S]*?)</script>", html_text) if len(m.group(1).strip()) > 100]
    for idx, sc_code in enumerate(scripts):
        fd, tmp_js = _tf.mkstemp(suffix=".js")
        os.close(fd)
        try:
            with open(tmp_js, "w", encoding="utf-8") as f:
                f.write(sc_code)
            chk = subprocess.run(["node", "--check", tmp_js], capture_output=True)
            if chk.returncode != 0:
                raise SystemExit('FATAL: assembled app.html script failed node --check' + chr(10) + chk.stderr.decode('utf-8', 'replace')[:1200])
        finally:
            try: os.remove(tmp_js)
            except Exception: pass
    print(f"Full assembled app.html syntax gate passed ({len(scripts)} script blocks).")

    subprocess.check_call(cmd, cwd=HERE)
    if has_res and mt:
        subprocess.check_call(
            [mt, "-nologo", "-manifest", "app.manifest", "-outputresource:" + OUT_EXE + ";#1"],
            cwd=HERE,
        )
    # Post-build functional smoke gate: verify canvas renders page 1 & clicking card 3 switches preview.
    subprocess.check_call([sys.executable, "-I", os.path.join(HERE, "smoke_gate.py"), OUT_EXE], cwd=HERE)
    print(f"Build OK -> {OUT_EXE} ({os.path.getsize(OUT_EXE) / 1024:.1f} KB)")


if __name__ == "__main__":
    main()
