"""Builds fixture.js for the JS test page (index.html) from a loaded photo, in GetLabelling's shape.

  C:\yolo\venv\Scripts\python.exe make_fixture.py [RUN_NO]

Then open index.html?test=1 in headless Edge (it needs --allow-file-access-from-files), e.g.
  msedge --headless=new --allow-file-access-from-files --virtual-time-budget=60000 --dump-dom "file:///.../index.html?test=1"
and read the <pre id="results"> block. index.html?view=edit / ?view=modal are for screenshots; narrow.html
shows it in a 400px frame (headless Edge won't lay out narrower than about 490px on its own).
"""
import base64, io, json, os, sys
from PIL import Image
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tools"))
import label_common as lc

RUN = sys.argv[1] if len(sys.argv) > 1 else "2610000001"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixture.js")
k = f"COMP_CODE = N'SDA' AND DOC_TYPE = N'TLB' AND DEPT_CODE = N'GEN' AND RUN_NO = N'{RUN}'"
h = lc.rows(f"SELECT * FROM dbo.TRN_LABEL WHERE {k}")[0]
tiles = lc.rows(f"SELECT * FROM dbo.TRN_LABEL_DETL WHERE {k} ORDER BY LINE_NO")
boxes = lc.rows(f"SELECT * FROM dbo.TRN_LABEL_BOX WHERE {k} ORDER BY LINE_NO")
classes = lc.rows(f"SELECT CLS_CODE AS code, CLS_NAME AS name, COLOUR AS colour, ACTIVE AS active FROM dbo.TRN_LABEL_CLS WHERE RUN_NO = N'{h['USE_CASE']}' ORDER BY LINE_NO")
used = {}
for b in boxes:
    used[b["CLS_CODE"]] = used.get(b["CLS_CODE"], 0) + 1

def uri(path, edge=None):
    full = os.path.join(lc.UPLOADS, path)
    if edge:
        img = Image.open(full).convert("RGB")
        img.thumbnail((edge, edge))
        buf = io.BytesIO()
        img.save(buf, "JPEG", quality=80)
        return "data:image/jpeg;base64," + base64.b64encode(buf.getvalue()).decode(), img.size
    return "data:image/jpeg;base64," + base64.b64encode(open(full, "rb").read()).decode(), None

photo, size = uri(h["SRC_IMG_PATH"], 1374)
data = {
    "denied": False, "found": True, "readOnly": False, "message": "", "submitInPanel": False,
    "header": {"runNo": RUN, "batchId": h["BATCH_ID"], "file": h["IMG_NAME"], "useCase": h["USE_CASE"], "status": h["LBL_STS"],
               "aiModel": h["AI_MODEL"], "progress": h["PROGRESS"], "split": h["DATA_SPLIT"]},
    "photo": {"img": photo, "w": size[0], "h": size[1], "error": ""},
    "grid": {"cols": h["TILE_COLS"], "rows": h["TILE_ROWS"], "imgW": h["IMG_W"], "imgH": h["IMG_H"]},
    "tiles": [{"no": t["LINE_NO"], "row": t["TILE_ROW"], "col": t["TILE_COL"], "x": t["X0"], "y": t["Y0"], "w": t["TILE_W"], "h": t["TILE_H"],
               "status": t["TILE_STS"], "remark": t["REMARKS"] or "", "aiBoxes": t["AI_BOX_CNT"], "checkedBy": t["CHK_BY"] or "",
               "boxes": [{"cls": b["CLS_CODE"], "box": [round(float(v) / 1000, 5) for v in b["BOX"].split(",")], "src": b["SRC"]}
                         for b in boxes if b["TILE_NO"] == t["LINE_NO"]]} for t in tiles],
    "classes": [{"code": c["code"], "name": c["name"], "colour": c["colour"], "active": c["active"] != "N", "used": used.get(c["code"], 0)} for c in classes],
}
tile_imgs = {str(t["LINE_NO"]): uri(t["IMG_PATH"])[0] for t in tiles}
with open(OUT, "w", encoding="utf-8") as fh:
    fh.write("window.FIXTURE = " + json.dumps(data) + ";\nwindow.FIXTURE_TILES = " + json.dumps(tile_imgs) + ";\n")
print(OUT, os.path.getsize(OUT) // 1024, "KB")
