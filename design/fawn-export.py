"""Renders the approved fawn animations for the app. fawn-pack.cs compresses them into Vendor/Fawn.

    python -I design/fawn-export.py
    dotnet run design/fawn-pack.cs        (afterwards)

then open http://localhost:8766/fawn-export.html and wait for the page title to read "done".
The page is built from fawn-states.html, with loop periods trimmed so every loop joins up.
"""
import http.server, pathlib, re, urllib.parse

here = pathlib.Path(__file__).resolve().parent
out = here.parent / "obj" / "fawn"

EXPORT = r"""
const SIZE = 240, FPS = 60, sharp = document.createElement("canvas"), frameOut = document.createElement("canvas");
sharp.width = sharp.height = SIZE*2; frameOut.width = frameOut.height = SIZE;
const wide = sharp.getContext("2d"), ctx = frameOut.getContext("2d", { willReadFrequently:true });
ctx.imageSmoothingQuality = "high";
// A see-through shadow suits the light and the dark card alike.
shade.material.transparent = true;
const lengths = { ready:9, paused:4.2, connecting:5.2, moving:6*TROT, installing:6*TROT };
async function pack(id) {
  const s = byId[id]; s.len = lengths[id] ?? s.len; s.fade = false;
  const count = Math.round(s.len*FPS), seen = new Map(), frames = [];
  for (let f = 0; f < count; f++) {
    wide.clearRect(0,0,SIZE*2,SIZE*2);
    draw(wide, id, f/FPS, s.deg, s.elev ?? 3, 2*SIZE/150*.85);
    ctx.clearRect(0,0,SIZE,SIZE); ctx.drawImage(sharp,0,0,SIZE,SIZE);
    const d = ctx.getImageData(0,0,SIZE,SIZE).data, keys = new Uint32Array(SIZE*SIZE);
    for (let i = 0; i < keys.length; i++) {
      let a = d[i*4+3]; if (a < 8) continue;
      a = a >= 240 ? 255 : (a & 0xF0) | 8;
      const k = ((d[i*4] & 0xF8) | 4) * 16777216 + ((d[i*4+1] & 0xF8) | 4) * 65536 + ((d[i*4+2] & 0xF8) | 4) * 256 + a;
      keys[i] = k; seen.set(k, (seen.get(k) || 0) + 1);
    }
    frames.push(keys);
  }
  const palette = [0, ...[...seen].sort((a,b) => b[1]-a[1]).slice(0,255).map(e => e[0])];
  const rgba = k => [Math.floor(k/16777216), Math.floor(k/65536)%256, Math.floor(k/256)%256, k%256];
  const table = palette.map(rgba), lookup = new Map(palette.map((k,i) => [k,i]));
  const index = k => {
    let i = lookup.get(k); if (i !== undefined) return i;
    const c = rgba(k); let best = 1e9;
    for (let j = 1; j < table.length; j++) { const t = table[j], e = (c[0]-t[0])**2 + (c[1]-t[1])**2 + (c[2]-t[2])**2 + 2*(c[3]-t[3])**2; if (e < best) { best = e; i = j; } }
    lookup.set(k, i); return i;
  };
  const head = new DataView(new ArrayBuffer(12 + palette.length*4));
  [70,65,87,78].forEach((c,i) => head.setUint8(i,c));
  head.setUint16(4,SIZE,true); head.setUint16(6,FPS,true); head.setUint16(8,count,true); head.setUint16(10,palette.length,true);
  table.forEach((c,i) => c.forEach((v,j) => head.setUint8(12+i*4+j,v)));
  const parts = [head.buffer]; let previous = new Uint8Array(SIZE*SIZE);
  for (const keys of frames) {
    const now = new Uint8Array(SIZE*SIZE), change = new Uint8Array(SIZE*SIZE);
    for (let i = 0; i < now.length; i++) { now[i] = keys[i] ? index(keys[i]) : 0; change[i] = now[i] ^ previous[i]; }
    previous = now; parts.push(change.buffer);
  }
  return new Blob(parts);
}
const only = new URLSearchParams(location.search).get("only")?.split(",");
let total = 0;
for (const s of cast) {
  if (only && !only.includes(s.id)) continue;
  // States with signs need their own dark drawing; the rest look right on either card.
  for (const night of s.over ? [false,true] : [false]) {
    dark = night; shade.material.opacity = .13;
    const file = await pack(s.id); total += file.size;
    shade.material.color.set("#7A3010");
    await fetch(`/save?name=${s.id}${night ? ".dark" : ""}.fawn`, { method:"POST", body:file });
    document.title = `${s.n}/${cast.length} ${s.id} ${(total/1048576).toFixed(1)} MB`;
  }
}
document.title = `done ${(total/1048576).toFixed(1)} MB`;
"""

def page():
    html = (here / "fawn-states.html").read_text(encoding="utf-8")
    def swap(old, new, count=None):
        nonlocal html
        assert html.count(old) == count if count else old in html, (old, html.count(old))
        html = html.replace(old, new)
    swap('shade.material.color.set(dark?"#312120":"#EED2B8")', 'shade.material.color.set("#7A3010")')
    # Ready: every motion fits the nine-second loop.
    swap("t*2*PI/3.2", "t*2*PI/3"); swap("t*2*PI/6.4", "t*2*PI/4.5"); swap("t*2*PI/5.2+.4", "t*2*PI/4.5+.4")
    swap("flick(4.3,1.2)", "flick(4.5,1.2)"); swap("flick(5.9,3.1)", "flick(9,3.1)")
    swap("wrap(t/3.7)*3.7, two=wrap(t/11.1)*11.1", "wrap(t/3)*3, two=wrap(t/9)*9"); swap("two>7.4", "two>6")
    # Trotting: the floor marks and blinks close their loop after six steps.
    swap("u=wrap(t*speed/2.6+i/4)", "u=wrap(t/(6*TROT)+i/4)")
    swap("wrap(t/3.1)*3.1", "wrap(t/(6*TROT))*(6*TROT)", 2)
    swap("requestAnimationFrame(tick);\n</script>", EXPORT + "</script>")
    return html.encode("utf-8")

class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args):
        super().__init__(*args, directory=str(here))
    def do_GET(self):
        if urllib.parse.urlparse(self.path).path != "/fawn-export.html":
            return super().do_GET()
        body = page()
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)
    def do_POST(self):
        name = urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query).get("name", [""])[0]
        if not re.fullmatch(r"[a-z]+(\.dark)?\.fawn", name):
            return self.send_error(400)
        out.mkdir(parents=True, exist_ok=True)
        (out / name).write_bytes(self.rfile.read(int(self.headers["Content-Length"])))
        self.send_response(204)
        self.end_headers()
    def log_message(self, *args):
        pass

http.server.ThreadingHTTPServer(("127.0.0.1", 8766), Handler).serve_forever()
