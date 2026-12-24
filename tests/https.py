"""Verify a real HTTPS request through the compiled service's SOCKS5 transport."""
import pathlib
import os
import shutil
import socket
import ssl
import struct
import subprocess
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlsplit

ROOT = pathlib.Path(__file__).resolve().parents[1]

PAGES = {
    "example.substack.com": "substackcdn.com",
    "www.walmart.com": "i5.walmartimages.com",
    "www.khanacademy.org": "cdn.kastatic.org",
}


class Page(BaseHTTPRequestHandler):
    def do_GET(self):
        hostname = self.headers["Host"]
        body = b"focusguard-local-tls-origin"
        content_type = "text/plain"
        if hostname in PAGES:
            body = ('<link rel="stylesheet" href="https://' + PAGES[hostname] + '/layout.css">').encode()
            content_type = "text/html"
        elif hostname in PAGES.values() and self.path == "/layout.css":
            body = b"main { display: grid; }"
            content_type = "text/css"
        self.send_response(200)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


def read_exact(sock, length):
    result = bytearray()
    while len(result) < length:
        chunk = sock.recv(length - len(result))
        if not chunk:
            raise EOFError("Unexpected end of SOCKS5 message")
        result.extend(chunk)
    return result


def connect(proxy, hostname, port):
    sock = socket.create_connection(("127.0.0.1", proxy), timeout=8)
    sock.sendall(bytes([5, 1, 0]))
    assert read_exact(sock, 2) == bytes([5, 0])
    name = hostname.encode("ascii")
    sock.sendall(bytes([5, 1, 0, 3, len(name)]) + name + struct.pack("!H", port))
    return sock, read_exact(sock, 10)[1]


def fetch(client, proxy, url):
    target = urlsplit(url)
    raw, status = connect(proxy, target.hostname, 443)
    with raw:
        assert status == 0, (target.hostname, status)
        with client.wrap_socket(raw, server_hostname=target.hostname) as tls:
            tls.sendall(f"GET {target.path} HTTP/1.0\r\nHost: {target.hostname}\r\n\r\n".encode())
            headers, body = tls.makefile("rb").read().split(b"\r\n\r\n", 1)
            assert b"200 OK" in headers
            return body


def verify():
    openssl = shutil.which("openssl") or str(
        pathlib.Path(os.environ["ProgramFiles"]) / "Git/usr/bin/openssl.exe"
    )
    with tempfile.TemporaryDirectory(prefix="fg-tls-") as folder:
        key = pathlib.Path(folder) / "private.pem"
        cert = pathlib.Path(folder) / "local.pem"
        hosts = ["permitted.test", *PAGES, *PAGES.values()]
        alt_names = ",".join("DNS:" + host for host in hosts)
        subprocess.run(
            [openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes",
             "-keyout", str(key), "-out", str(cert), "-days", "1",
             "-subj", "/CN=permitted.test", "-addext", "subjectAltName=" + alt_names],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
        server = ThreadingHTTPServer(("127.0.0.1", 0), Page)
        origin = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        origin.load_cert_chain(cert, key)
        server.socket = origin.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        proc = subprocess.Popen(
            [str(ROOT / "build/FocusGuard.Tests.exe"), "--proxy-fixture", str(server.server_port)],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
        )
        try:
            proxy = int(proc.stdout.readline())
            raw, status = connect(proxy, "permitted.test", server.server_port)
            assert status == 0
            client = ssl.create_default_context(cafile=str(cert))
            with client.wrap_socket(raw, server_hostname="permitted.test") as tls:
                tls.sendall(b"GET / HTTP/1.0\r\nHost: permitted.test\r\n\r\n")
                response = tls.makefile("rb").read()
                assert b"200 OK" in response and b"focusguard-local-tls-origin" in response
            for page, resource in PAGES.items():
                raw, status = connect(proxy, resource, 443)
                with raw:
                    assert status == 2, "Resource opened before its page"
                html = fetch(client, proxy, f"https://{page}/").decode()
                stylesheet = html.split('href="', 1)[1].split('"', 1)[0]
                assert urlsplit(stylesheet).hostname == resource
                assert fetch(client, proxy, stylesheet) == b"main { display: grid; }"
                raw, status = connect(proxy, resource, 8080)
                with raw:
                    assert status == 2, "Unexpected allowance on another port"
                print("PASS local HTTPS page and stylesheet", page, resource)
            raw, status = connect(proxy, "unlisted.test", server.server_port)
            with raw:
                assert status == 2
            raw, status = connect(proxy, "check.focusguard.invalid", 80)
            with raw:
                assert status == 0
                raw.sendall(b"GET / HTTP/1.0\r\nHost: check.focusguard.invalid\r\n\r\n")
                assert b"This browser reached FocusGuard" in raw.makefile("rb").read()
            print("PASS HTTPS hostname and certificate, denied TLS destination, and local routing check")
        finally:
            proc.communicate("\n", timeout=10)
            server.shutdown()
            server.server_close()


if __name__ == "__main__":
    verify()
