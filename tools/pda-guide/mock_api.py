"""Local-only screenshot fixture. No ERP, credentials, or persistent database."""
import json
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import urlparse

count = dict(countNumber="DEMO-20261217",description="演示库存盘点",siteCode="DEMO",warehouseCode="WH01",countDate="2026-12-17T00:00:00",statusCode=0,countType="2",canSubmit=True,cannotSubmitReason=None)
rows = {}
class Handler(BaseHTTPRequestHandler):
    def send(self, status, data):
        raw=json.dumps(data,ensure_ascii=False).encode("utf-8")
        self.send_response(status); self.send_header("Content-Type","application/json"); self.send_header("Content-Length",str(len(raw))); self.end_headers(); self.wfile.write(raw)
    def read_body(self):
        # Android HttpClient JsonContent may send HTTP/1.1 chunked requests.
        if "chunked" in self.headers.get("Transfer-Encoding","").lower():
            data=bytearray()
            while True:
                line=self.rfile.readline(128)
                size=int(line.split(b";",1)[0].strip(),16)
                if size==0:
                    while self.rfile.readline() not in (b"\r\n",b"\n",b""): pass
                    break
                if len(data)+size>65536: raise ValueError("Demo request too large")
                data.extend(self.rfile.read(size))
                if self.rfile.read(2)!=b"\r\n": raise ValueError("Invalid chunk framing")
            raw=bytes(data)
        else:
            size=int(self.headers.get("Content-Length","0"))
            if not 0<=size<=65536: raise ValueError("Demo request too large")
            raw=self.rfile.read(size)
        return json.loads(raw or b"{}")
    def route(self):
        p=urlparse(self.path).path
        if p=="/health": return self.send(200,{"service":"StockCount.Api"})
        if self.headers.get("X-StockCount-Environment")!="Test": return self.send(403,{"code":"DEMO_ONLY","title":"仅供测试演示"})
        env={"environment":"Test"}
        try:
            b=self.read_body()
            if not isinstance(b,dict): raise ValueError("Expected JSON object")
        except (ValueError, EOFError):
            return self.send(400,{"code":"DEMO_INVALID_BODY","title":"演示请求格式无效"})
        if p=="/ready": return self.send(200,{"database":"Reachable"})
        if p=="/api/v1/inventory-counts": return self.send(200,dict(env,items=[count],nextCursor=None))
        if p=="/api/v1/inventory-counts/"+count["countNumber"]: return self.send(200,dict(env,count=count))
        if p.endswith("/locations/resolve"):
            if not isinstance(b.get("rawCode"),str): return self.send(400,{"code":"LOCATION_REQUEST_INVALID","title":"缺少库位扫码内容"})
            loc=b["rawCode"].removeprefix("LC.")
            if loc not in ("A-01-01","A-01-02"): return self.send(404,{"code":"LOCATION_NOT_FOUND"})
            return self.send(200,dict(env,locationCode=loc,siteCode="DEMO",warehouseCode="WH01",isValid=True,message=None))
        if p.endswith("/labels/resolve"):
            box=b["rawQrCode"].split("@@")[0].removeprefix("ID.")
            if box not in ("BOX-DEMO-001","BOX-DEMO-002"): return self.send(404,{"code":"LABEL_NOT_FOUND"})
            old=rows.get(box); mode="New" if old is None else "Update" if old["locationCode"]==b.get("locationCode") else "LocationConflict"
            msg="该箱已在其他库位盘点，请核对原库位。" if mode=="LocationConflict" else None
            return self.send(200,dict(env,boxNumber=box,itemCode="ITEM-DEMO-01",itemName="示例零部件",specification="M8 × 30",lotNumber="LOT-DEMO",stockUnit="PCS",labelQty=100,labelStatusCode=1,alreadyRecordedInCount=old is not None,decision=dict(mode=mode,existing=old,message=msg)))
        if p.startswith("/api/v1/inventory-counts/"+count["countNumber"]+"/items") and self.command in ("POST","PATCH"):
            box=b["boxNumber"]; qty=b["countedQtyStu"]; loc=b["countedLocation"]; old=rows.get(box)
            if box=="BOX-DEMO-002": return self.send(503,{"code":"SUBMISSION_OUTCOME_UNKNOWN","title":"演示：暂时无法确认提交结果"})
            update=self.command=="PATCH"
            if update and (not old or old["locationCode"]!=loc or old["version"]!=b.get("expectedVersion")):
                return self.send(409,{"code":"UPDATE_VERSION_CONFLICT","title":"盘点记录已变化，请重新扫码"})
            if not update and old: return self.send(409,{"code":"BOX_ALREADY_RECORDED","title":"该箱号已扫描！"})
            detail=old["detailId"] if old else "1001"
            rows[box]=dict(detailId=detail,countNumber=count["countNumber"],boxNumber=box,locationCode=loc,quantityStu=qty,quantityPcu=qty,stockUnit="PCS",updatedAt="2026-12-17T08:00:00",version=("B" if update else "A")*64)
            return self.send(200 if update else 201,dict(env,countNumber=count["countNumber"],boxNumber=box,detailId=detail,savedQtyStu=qty,savedQtyPcu=qty,stockUnit="PCS",requestId=self.headers["Idempotency-Key"],status="Committed",replayed=False,operation="Update" if update else "Insert",locationCode=loc))
        if p.endswith("/history") or p.endswith("/items"):
            items=[dict(x,itemCode="ITEM-DEMO-01",lotNumber="LOT-DEMO",packageUnit="PCS",createdAt="2026-12-17T08:00:00") for x in rows.values()]
            return self.send(200,dict(env,items=items,nextCursor=None,totalCount=len(items),filteredCount=len(items)))
        if "/submissions/" in p: return self.send(404,{"code":"SUBMISSION_NOT_FOUND"})
        return self.send(404,{"code":"NOT_FOUND"})
    do_GET=do_POST=do_PATCH=route
HTTPServer(("127.0.0.1",5080),Handler).serve_forever()
