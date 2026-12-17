"""Drive only the isolated demo APK, capture actual Android framebuffer."""
import re, subprocess, time, pathlib, xml.etree.ElementTree as ET
out=pathlib.Path("pda-guide-output/screenshots"); out.mkdir(parents=True,exist_ok=True)
pkg="com.dreamer.stockcount.pad.demo"
def adb(*args): return subprocess.check_output(["adb",*args],timeout=35)
def shell(*args): return adb("shell",*args)
def nodes():
    try:
        shell("rm","-f","/sdcard/pda-guide.xml")
        result=shell("uiautomator","dump","/sdcard/pda-guide.xml")
        if b"ERROR" in result: return []
        return list(ET.fromstring(shell("cat","/sdcard/pda-guide.xml")).iter("node"))
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired, ET.ParseError):
        return []
def wait_for(text, timeout=40):
    end=time.monotonic()+timeout
    while time.monotonic()<end:
        for x in nodes():
            if text in (x.get("text",""),x.get("content-desc","")): return x
        time.sleep(.35)
    shot("diagnostic-ui-timeout")
    (out.parent/"last-ui.xml").write_bytes(shell("cat","/sdcard/pda-guide.xml") if nodes() else b"<unavailable/>")
    raise RuntimeError("UI not found: "+text)
def tap_node(n):
    a,b,c,d=map(int,re.findall(r"\d+",n.attrib["bounds"])); shell("input","tap",str((a+c)//2),str((b+d)//2))
def tap(text): tap_node(wait_for(text)); time.sleep(.25)
def shot(name):
    data=adb("exec-out","screencap","-p")
    assert data[:8]==b"\x89PNG\r\n\x1a\n",name
    target=out.parent if name.startswith("diagnostic-") else out
    (target/(name+".png")).write_bytes(data)
    print("Captured", name, flush=True)
def scan(s): shell("am","broadcast","-a","com.service.scanner.data","-p",pkg,"--es","ScanCode",s)
def box(n): scan("ID.BOX-DEMO-"+n+"@@MT.ITEM-DEMO-01@@LT.LOT-DEMO@@QT.100")
def qty(value):
    for n in nodes():
        if n.get("class")=="android.widget.EditText":
            tap_node(n); shell("input","text",str(value)); return
    raise RuntimeError("Quantity input missing")
shell("wm","size","720x1280"); shell("wm","density","240")
shell("input","keyevent","82")
shell("monkey","-p",pkg,"-c","android.intent.category.LAUNCHER","1")
time.sleep(10)
shot("diagnostic-startup")
wait_for("DEMO-20261217",90); shot("01-count-list")
tap("DEMO-20261217"); wait_for("请先扫描库位"); scan("LC.A-01-01"); wait_for("A-01-01"); shot("02-location")
box("001"); wait_for("BOX-DEMO-001"); shot("03-box")
qty(100); time.sleep(.4); shot("04-quantity"); shell("input","keyevent","4"); time.sleep(.3); tap("提交盘点"); wait_for("提交成功！"); shot("05-success")
time.sleep(5); scan("LC.A-01-02"); wait_for("A-01-02"); shot("06-new-location")
box("001"); wait_for("禁止提交"); shot("09-conflict")
scan("LC.A-01-01"); wait_for("A-01-01"); box("001"); wait_for("更新盘点"); shot("07-update")
qty(98); shell("input","keyevent","4"); time.sleep(.3); tap("更新盘点"); wait_for("更新成功！"); shot("08-update-success")
time.sleep(5); box("002"); wait_for("BOX-DEMO-002"); qty(50); shell("input","keyevent","4"); time.sleep(.3); tap("提交盘点"); wait_for("检查提交结果"); shot("10-pending")
print("All ten screenshot states captured.")
