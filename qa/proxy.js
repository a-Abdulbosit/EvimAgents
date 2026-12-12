// Stand-in for nginx in front of the app. LIMIT bytes like client_max_body_size (default nginx: 1 MB).
const http = require("http")
const LIMIT = Number(process.env.LIMIT || 1048576), PORT = Number(process.env.PPORT || 5081)
const log = []
http.createServer((req, res) => {
  const len = Number(req.headers["content-length"] || 0)
  if (req.url === "/__log") { res.end(JSON.stringify(log)); return }
  if (req.url === "/__clear") { log.length = 0; res.end("ok"); return }
  if (len > LIMIT) {
    log.push({ m: req.method, u: req.url, len, status: 413 })
    req.resume()
    res.writeHead(413, { "Content-Type": "text/html" })
    res.end("<html><head><title>413 Request Entity Too Large</title></head><body><center><h1>413 Request Entity Too Large</h1></center><hr><center>nginx</center></body></html>")
    return
  }
  const p = http.request({ host: "127.0.0.1", port: 5080, path: req.url, method: req.method, headers: req.headers }, (r) => {
    if (req.url.startsWith("/api")) log.push({ m: req.method, u: req.url, len, status: r.statusCode })
    res.writeHead(r.statusCode, r.headers); r.pipe(res)
  })
  p.on("error", () => { res.writeHead(502); res.end("bad gateway") })
  req.pipe(p)
}).listen(PORT, () => console.log("proxy", PORT, "limit", LIMIT))
