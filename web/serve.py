# A small file server for trying a WebAssembly page here: serves the folder it is started in, writes whatever
# the page posts to /report into the file given as the second argument, and whatever it posts to /save/<name>
# into a file of that name beside the report (for a test page handing over what it drew).
import http.server, os, re, sys
class H(http.server.SimpleHTTPRequestHandler):
    def do_POST(self):
        n = int(self.headers.get('Content-Length', 0))
        body = self.rfile.read(n)
        if self.path.startswith('/save/'):
            name = re.sub(r'[^A-Za-z0-9._-]', '_', self.path[6:].split('?')[0]) or 'saved'
            open(os.path.join(os.path.dirname(os.path.abspath(sys.argv[2])), name), 'wb').write(body)
        else:
            open(sys.argv[2], 'wb').write(body)
        self.send_response(200); self.end_headers()
    # With PAGES=1 in the environment the server answers as GitHub Pages does to a site that has lost its .nojekyll:
    # every path with a part whose name starts with "_" or "." is not there (404). A packed site must still run.
    # With GETLOG=<file> every path asked for is written on a line of that file (to see what a load downloads);
    # with NOSTORE=1 every answer tells the browser to keep nothing in its ordinary cache, so that whatever a load
    # does not download must have come from the copy the page keeps itself (worker.js).
    def do_GET(self):
        path = self.path.split('?')[0].split('#')[0]
        if os.environ.get('GETLOG'):
            with open(os.environ['GETLOG'], 'a') as f: f.write(self.path + '\n')
        if os.environ.get('PAGES') and any(part[:1] in ('_', '.') for part in path.split('/') if part):
            self.send_error(404, 'left out, as GitHub Pages leaves out names that start with "_" or "."'); return
        super().do_GET()
    def end_headers(self):
        if os.environ.get('NOSTORE'): self.send_header('Cache-Control', 'no-store')
        super().end_headers()
    do_HEAD = do_GET
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(('127.0.0.1', int(sys.argv[1])), H).serve_forever()
