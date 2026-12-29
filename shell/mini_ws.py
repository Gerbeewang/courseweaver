"""Minimal WebSocket client for Chrome DevTools Protocol (Python standard library only).

Implements just enough RFC 6455 (text frames, masking, ping/pong, close, fragmentation)
so shell/smoke_gate.py can run without installing any pip packages.
"""
import base64
import hashlib
import os
import socket
import struct
import urllib.parse


class SimpleWebSocket:
    def __init__(self, url, timeout=10):
        u = urllib.parse.urlparse(url)
        host = u.hostname
        port = u.port or 80
        path = u.path or "/"
        if u.query:
            path += "?" + u.query

        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.settimeout(timeout)
        key = base64.b64encode(os.urandom(16)).decode("ascii")
        req = (
            f"GET {path} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        self.sock.sendall(req.encode("ascii"))

        # Read HTTP response headers
        resp = b""
        while b"\r\n\r\n" not in resp:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise RuntimeError("WebSocket handshake closed unexpectedly")
            resp += chunk
        head, rest = resp.split(b"\r\n\r\n", 1)
        if b"101" not in head.split(b"\r\n", 1)[0]:
            raise RuntimeError("WebSocket handshake failed: " + head.decode("latin1", "replace").splitlines()[0])
        expected = base64.b64encode(hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode("ascii")).digest())
        if expected not in head:
            raise RuntimeError("Invalid Sec-WebSocket-Accept in handshake response")

        self._buf = bytearray(rest)
        self._closed = False

    def settimeout(self, t):
        self.sock.settimeout(t)

    def _read_exact(self, n):
        while len(self._buf) < n:
            chunk = self.sock.recv(max(4096, n - len(self._buf)))
            if not chunk:
                raise RuntimeError("WebSocket connection closed")
            self._buf.extend(chunk)
        out = bytes(self._buf[:n])
        del self._buf[:n]
        return out

    def _send_frame(self, opcode, payload):
        header = bytearray([0x80 | (opcode & 0x0F)])
        mask_bit = 0x80
        n = len(payload)
        if n < 126:
            header.append(mask_bit | n)
        elif n < 65536:
            header.append(mask_bit | 126)
            header.extend(struct.pack(">H", n))
        else:
            header.append(mask_bit | 127)
            header.extend(struct.pack(">Q", n))
        mask = os.urandom(4)
        header.extend(mask)
        masked = bytes(b ^ mask[i & 3] for i, b in enumerate(payload))
        self.sock.sendall(bytes(header) + masked)

    def send(self, text):
        self._send_frame(0x1, text.encode("utf-8"))

    def recv(self):
        chunks = []
        opcode_start = None
        while True:
            b0, b1 = self._read_exact(2)
            fin = (b0 & 0x80) != 0
            opcode = b0 & 0x0F
            masked = (b1 & 0x80) != 0
            length = b1 & 0x7F
            if length == 126:
                (length,) = struct.unpack(">H", self._read_exact(2))
            elif length == 127:
                (length,) = struct.unpack(">Q", self._read_exact(8))
            mask = self._read_exact(4) if masked else None
            payload = self._read_exact(length)
            if mask:
                payload = bytes(b ^ mask[i & 3] for i, b in enumerate(payload))

            if opcode == 0x8:  # close
                self._closed = True
                raise RuntimeError("WebSocket closed by peer")
            elif opcode == 0x9:  # ping -> pong
                self._send_frame(0xA, payload)
                continue
            elif opcode == 0xA:  # pong
                continue

            if opcode in (0x1, 0x2):
                opcode_start = opcode
                chunks = [payload]
            elif opcode == 0x0 and chunks:
                chunks.append(payload)
            if fin and chunks:
                data = b"".join(chunks)
                return data.decode("utf-8")

    def close(self):
        if not self._closed:
            try:
                self._send_frame(0x8, b"")
            except Exception:
                pass
            self._closed = True
        try:
            self.sock.close()
        except Exception:
            pass


def create_connection(url, timeout=10, **kwargs):
    return SimpleWebSocket(url, timeout=timeout)
