# -*- coding: utf-8 -*-
"""Run the automated test suites sequentially with isolation and cleanup.

Usage (from repository root, after `python shell/build.py` and `pip install -r requirements-dev.txt`):
    python tests/run_all.py            # default curated set (fast-ish, broad coverage)
    python tests/run_all.py --all      # include slower multi-window / stress suites
"""
import os
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
EXE = os.path.join(ROOT, "release", "courseweaver.exe")
PTR = os.path.join(os.path.dirname(EXE), "cw_data_dir.txt")

CORE_SUITES = [
    "test_core_regression.py",
    "test_boundaries.py",
    "test_motion_ux.py",
    "test_context_wheel.py",
    "test_settings_and_blank_pages.py",
    "test_all_dialogs_layout.py",
    "test_exit_dialog.py",
    "test_mcp_atomic_and_fixes.py",
]

EXTRA_SUITES = [
    "test_mcp_pro.py",
    "test_mcp_dialog_workbuddy.py",
    "test_multiwindow_routing.py",
    "test_devils_advocate_cross.py",
    "test_browser_tabs.py",
    "test_tab_rename_and_flow.py",
    "test_win_numbers_and_keys.py",
    "test_tab_smoothness.py",
]


def restore_pointer(bak):
    try:
        if os.path.exists(PTR):
            os.remove(PTR)
        if bak is not None:
            with open(PTR, "wb") as f:
                f.write(bak)
    except Exception:
        pass


def main():
    ptr_bak = open(PTR, "rb").read() if os.path.exists(PTR) else None
    suites = CORE_SUITES + (EXTRA_SUITES if "--all" in sys.argv else [])
    results = []

    try:
        for s in suites:
            print(f"\n========== Running {s} ==========", flush=True)
            if os.path.exists(PTR):
                os.remove(PTR)
            t0 = time.time()
            p = subprocess.run([sys.executable, "-I", os.path.join(HERE, s)], cwd=ROOT, timeout=240)
            dt = time.time() - t0
            ok = (p.returncode == 0)
            results.append((s, ok, round(dt, 1)))
            print(f"--> {s}: {'PASS' if ok else 'FAIL'} ({dt:.1f}s)", flush=True)
            restore_pointer(ptr_bak)
            time.sleep(2.0)  # give OS time to release debug ports and close windows
    finally:
        restore_pointer(ptr_bak)

    print("\n================ SUMMARY ================")
    ok_count = sum(1 for _, ok, _ in results if ok)
    for s, ok, dt in results:
        print(f"  [{'PASS' if ok else 'FAIL'}] {s:38s} {dt:6.1f}s")
    print(f"{ok_count}/{len(results)} suites passed.")
    sys.exit(0 if ok_count == len(results) else 1)


if __name__ == "__main__":
    main()
