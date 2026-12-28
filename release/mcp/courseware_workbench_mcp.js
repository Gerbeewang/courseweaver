#!/usr/bin/env node
/**
 * 课件工作台 MCP Server (stdio transport, zero external npm dependencies)
 *
 * Connects to the running "课件工作台.exe" desktop app via its local HTTP bridge (127.0.0.1 only).
 * The desktop app auto-starts its bridge on port 17863 (fallback 17864..17868) and writes the
 * active port to %LOCALAPPDATA%\CoursewareWorkbench\bridge_port.txt.
 *
 * Usage in Claude Desktop / Cursor / ZCode MCP settings:
 * {
 *   "mcpServers": {
 *     "courseware-workbench": {
 *       "command": "node",
 *       "args": ["C:/path/to/courseware_workbench_mcp.js"]
 *     }
 *   }
 * }
 */
'use strict';

const http = require('http');
const fs = require('fs');
const os = require('os');
const path = require('path');

const TOOLS = [
  {
    name: 'get_workbench_status',
    description: '获取「课件工作台」当前状态：是否已打开课件、文件名、总页数、当前页、是否有未保存修改、可撤销步数，以及推荐工作流。当用户说「开始」「按批注修改」时，先调用本工具。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'list_pages',
    description: '列出课件所有页面的序号、标题、页面ID(data-wb-uid)、批注意图(intent: keep/modify/redesign/generate)、未完成的普通批注，以及 markupNotes（图钉/矩形/椭圆/圈画定点批注，附带圈内元素原文提示，请只针对这些指定元素做定点修改）。修改前先调用它来了解每一页的要求。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'get_page_html',
    description: '读取指定页的完整 HTML 源码（不含 <html>/<body> 外层）及该页的未完成批注。同时会让工作台跳转到该页供用户查看。',
    inputSchema: {
      type: 'object',
      properties: {
        pageIndex: { type: 'number', description: '页码，从 1 开始（对应 list_pages 的 pageIndex）' },
        pageId: { type: 'string', description: '可选，页面的 data-wb-uid 标识（优先于 pageIndex）' },
      },
    },
  },
  {
    name: 'update_page_html',
    description: '用修改后的 HTML 替换工作台中指定页的 HTML（作者界面实时更新，且支持 Ctrl+Z 撤销）。只修改该页需要的部分，不要改 data-wb-uid。传入的是该页根元素的完整 HTML（如 <section ...>...</section>）。',
    inputSchema: {
      type: 'object',
      properties: {
        pageIndex: { type: 'number', description: '目标页码（从 1 开始）' },
        pageId: { type: 'string', description: '可选，页面 data-wb-uid（优先于 pageIndex）' },
        html: { type: 'string', description: '修改后该页的完整 HTML 元素代码（不要包含 markdown 代码块包裹）' },
      },
      required: ['html'],
    },
  },
  {
    name: 'insert_page',
    description: '在指定页后面插入一页全新设计的页面（用于 intent=generate 的新增页需求或按作者批注扩写新页）。html 传完整的 <section class="...">...</section> 页面元素，类名/结构尽量与同课件其它页保持一致。',
    inputSchema: {
      type: 'object',
      properties: {
        afterPageIndex: { type: 'number', description: '插入到哪一页的后面（从 1 开始；例如 afterPageIndex=2 表示插入为第 3 页）' },
        html: { type: 'string', description: '新生成页面的完整 HTML 元素代码' },
        title: { type: 'string', description: '若未提供 html，默认占位标题' },
        intent: { type: 'string', enum: ['modify', 'redesign', 'generate'], description: '插入后页面的批注状态，通常传 modify' },
        note: { type: 'string', description: '给这一页附加一条新批注（可选）' },
      },
    },
  },
  {
    name: 'mark_notes_done',
    description: '把已经处理完的批注标记为「已完成」，这样下一轮用户继续批注导出时不会重复执行已完成的旧批注。不传 pageIndex 表示把所有已完成批注全部归档（或传 pageIds 数组指定页）。',
    inputSchema: {
      type: 'object',
      properties: {
        pageIndex: { type: 'number', description: '只标记这一页（从 1 开始）' },
        pageIds: { type: 'array', items: { type: 'string' }, description: '可选，只标记这些 data-wb-uid 的页' },
      },
    },
  },
  {
    name: 'set_page_note',
    description: '给指定页添加一条批注或设置批注类型（用于记录你的修改说明、或作者通过 MCP 下达的新要求）。',
    inputSchema: {
      type: 'object',
      properties: {
        pageIndex: { type: 'number', description: '页码（从 1 开始）' },
        intent: { type: 'string', enum: ['modify', 'redesign', 'generate'] },
        note: { type: 'string', description: '批注内容' },
      },
      required: ['note'],
    },
  },
  {
    name: 'navigate_to_page',
    description: '让工作台跳转到指定页（方便展示某页给用户看）。',
    inputSchema: {
      type: 'object',
      required: ['pageIndex'],
      properties: { pageIndex: { type: 'number', description: '页码，从 1 开始' } },
    },
  },
  {
    name: 'undo',
    description: '撤销工作台上一次操作（等价于在工作台按 Ctrl+Z）。若用户不满意你的修改，可调用此工具回退。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'save_workbench',
    description: '保存当前课件 HTML 到磁盘。注意：如果是新建或首次保存的课件，会弹出系统另存为对话框请作者选择保存位置，若作者取消则返回未保存。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
  {
    name: 'get_whole_html',
    description: '获取当前工作台完整课件的 HTML（不含工作台界面外壳）。页面很多或需要做全局样式统一调整时使用。',
    inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  },
];

function candidatePorts() {
  const ports = [];
  const envPort = parseInt(process.env.CW_BRIDGE_PORT || '', 10);
  if (envPort) ports.push(envPort);
  try {
    const pf = path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), 'CoursewareWorkbench', 'bridge_port.txt');
    if (fs.existsSync(pf)) {
      const p = parseInt(fs.readFileSync(pf, 'utf8').trim(), 10);
      if (p && !ports.includes(p)) ports.push(p);
    }
  } catch (_) {}
  for (let p = 17863; p <= 17868; p++) if (!ports.includes(p)) ports.push(p);
  return ports;
}

function postJson(port, urlPath, payload, timeoutMs = 35000) {
  return new Promise((resolve) => {
    const data = Buffer.from(JSON.stringify(payload || {}), 'utf8');
    const req = http.request(
      {
        host: '127.0.0.1',
        port,
        path: urlPath,
        method: 'POST',
        timeout: timeoutMs,
        headers: { 'Content-Type': 'application/json; charset=utf-8', 'Content-Length': data.length },
      },
      (res) => {
        const chunks = [];
        res.on('data', (c) => chunks.push(c));
        res.on('end', () => {
          try {
            resolve({ okHttp: true, body: JSON.parse(Buffer.concat(chunks).toString('utf8')) });
          } catch (e) {
            resolve({ okHttp: false, error: '非 JSON 响应: ' + e.message });
          }
        });
      }
    );
    req.on('timeout', () => {
      req.destroy();
      resolve({ okHttp: false, timeout: true, error: '请求超时' });
    });
    req.on('error', (err) => {
      resolve({ okHttp: false, error: err.message });
    });
    req.write(data);
    req.end();
  });
}

async function callBridge(tool, args) {
  for (const p of candidatePorts()) {
    const r = await postJson(p, '/exec', { tool, args }, 35000);
    if (r.okHttp && r.body) return r.body;
  }
  return {
    ok: false,
    error:
      '未连接到运行中的「课件工作台」。请先双击桌面上的「课件工作台」快捷方式打开软件并打开你的课件，然后再让智能体执行修改。',
  };
}

// ---------------- Minimal MCP stdio JSON-RPC 2.0 server ----------------
let buffer = Buffer.alloc(0);

function sendMessage(obj) {
  const body = Buffer.from(JSON.stringify(obj), 'utf8');
  // Support both newline-delimited JSON (MCP stdio standard) and Content-Length framing.
  process.stdout.write(body.toString('utf8') + '\n');
}

function handleLine(line) {
  line = line.trim();
  if (!line) return;
  let msg;
  try {
    msg = JSON.parse(line);
  } catch (e) {
    return;
  }
  if (!msg.method) return;

  const reply = (result) => {
    if (msg.id !== undefined) sendMessage({ jsonrpc: '2.0', id: msg.id, result });
  };
  const replyError = (code, message) => {
    if (msg.id !== undefined) sendMessage({ jsonrpc: '2.0', id: msg.id, error: { code, message } });
  };

  switch (msg.method) {
    case 'initialize':
      reply({
        protocolVersion: msg.params?.protocolVersion || '2024-11-05',
        capabilities: { tools: {} },
        serverInfo: { name: 'courseware-workbench', version: '1.0.0' },
        instructions:
          '你已连接到「课件工作台」。当用户说「开始」「按批注修改」「帮我改课件」时：先调用 get_workbench_status 和 list_pages 查看哪些页有批注，然后用 get_page_html 读取对应页源码，按批注修改后调用 update_page_html 写回工作台（作者界面实时刷新且可撤销）。对于 intent=generate 的新增页用 insert_page 在指定位置插入并替换占位页。处理完一批批注后调用 mark_notes_done 将其标为已完成，最后询问作者是否保存（或调用 save_workbench）。全部修改完成后告诉作者在工作台里查看效果。',
      });
      break;
    case 'notifications/initialized':
    case 'initialized':
      break;
    case 'ping':
      reply({});
      break;
    case 'tools/list':
      reply({ tools: TOOLS });
      break;
    case 'tools/call': {
      const name = msg.params?.name;
      const args = msg.params?.arguments || {};
      callBridge(name, args)
        .then((res) => {
          reply({
            content: [{ type: 'text', text: JSON.stringify(res, null, 2) }],
            isError: !!(res && res.ok === false),
          });
        })
        .catch((err) => {
          reply({
            content: [{ type: 'text', text: JSON.stringify({ ok: false, error: String(err) }) }],
            isError: true,
          });
        });
      break;
    }
    default:
      if (msg.id !== undefined) replyError(-32601, 'Method not found: ' + msg.method);
  }
}

// Handle Content-Length headers if a client uses LSP-style framing; also handle newline JSON.
function processBuffer() {
  while (buffer.length > 0) {
    const headerEnd = buffer.indexOf('\r\n\r\n');
    if (headerEnd !== -1) {
      const header = buffer.slice(0, headerEnd).toString('utf8');
      const m = header.match(/Content-Length:\s*(\d+)/i);
      if (m) {
        const len = parseInt(m[1], 10);
        if (buffer.length < headerEnd + 4 + len) return; // wait for more bytes
        const body = buffer.slice(headerEnd + 4, headerEnd + 4 + len).toString('utf8');
        buffer = buffer.slice(headerEnd + 4 + len);
        try { handleLine(body); } catch (_) {}
        continue;
      }
    }
    const nl = buffer.indexOf('\n');
    if (nl === -1) return;
    const line = buffer.slice(0, nl).toString('utf8');
    buffer = buffer.slice(nl + 1);
    if (line.trim()) handleLine(line);
  }
}

process.stdin.on('data', (chunk) => {
  buffer = Buffer.concat([buffer, chunk]);
  processBuffer();
});
process.stdin.on('end', () => process.exit(0));
process.on('uncaughtException', (err) => {
  // Never crash the stdio loop on unexpected exceptions.
  try { fs.appendFileSync(path.join(os.tmpdir(), 'cw_mcp_err.log'), String(err && err.stack || err) + '\n'); } catch (_) {}
});
