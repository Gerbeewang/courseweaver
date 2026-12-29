# -*- coding: utf-8 -*-
"""Shared test paths and synthetic fixtures (no personal desktop files required)."""
import os

TESTS_DIR = os.path.dirname(os.path.abspath(__file__))
ROOT_DIR = os.path.dirname(TESTS_DIR)
FIXTURES_DIR = os.path.join(TESTS_DIR, "fixtures")


def get_exe_path():
    custom = os.environ.get("CW_TEST_EXE")
    if custom:
        return custom
    return os.path.join(ROOT_DIR, "release", "courseweaver.exe")


def make_large_deck_html(page_count=66, min_bytes=0, title="示例课件"):
    """Generate a deterministic multi-slide HTML fixture with .reveal classes and optional embedded filler."""
    parts = [
        '<!doctype html><html lang="zh-CN"><head><meta charset="utf-8">',
        f'<title>{title}</title>',
        '<style>.slide{width:1920px;height:1080px;padding:80px;box-sizing:border-box;position:relative}'
        '.reveal{opacity:1;transform:none}h1{font-size:56px}</style>',
        '</head><body><main class="deck-stage" id="deckStage">',
    ]
    for i in range(1, page_count + 1):
        parts.append(
            f'<section class="slide" data-p="{i}" id="slide-{i}">'
            f'<h1 class="reveal">第 {i} 页 · 章节示例标题</h1>'
            f'<p class="reveal">这是第 {i} 页的测试正文内容，用于验证分页识别、缩略图渲染和导出功能。</p>'
            f'</section>'
        )
    parts.append('</main></body></html>')
    html = ''.join(parts)
    if len(html.encode("utf-8")) < min_bytes:
        # Pad with an inert comment block so large-file source-editor tests have realistic payload size
        pad_len = min_bytes - len(html.encode("utf-8")) + 1024
        filler = "<!-- " + ("0123456789abcdef" * ((pad_len // 16) + 1))[:pad_len] + " -->\n"
        html = html.replace("</body>", filler + "</body>")
    return html


def write_fixture_deck(filename, page_count=66, min_bytes=0):
    path = os.path.join(FIXTURES_DIR, filename)
    html = make_large_deck_html(page_count=page_count, min_bytes=min_bytes)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(html)
    return path
