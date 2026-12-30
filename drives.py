# Runs on the machine with the drives, over ssh. Read-only: prints one JSON line when there is something new.
# "io" every 2 seconds (MB/s per disk), "drives" every 10 minutes (health, temperature, pools).
import json, re, subprocess, time


def run(*command):
    return subprocess.run(command, capture_output=True, text=True, timeout=60).stdout


def health():
    status = run("zpool", "status", "-LP")
    disks, old, faults = [], [], {}
    for name, state, *errors in re.findall(r"^\s+/dev/(sd[a-z]+|nvme\d+n\d+)(?:p?\d+)?\s+(\w+)\s+(\S+)\s+(\S+)\s+(\S+)", status, re.M):
        faults[name] = state.lower() if state != "ONLINE" else "read errors" if set(errors) != {"0"} else ""
    for name, fault in sorted(faults.items()):
        if not name.startswith("sd"):
            continue
        s = json.loads(run("smartctl", "-j", "-n", "standby", "-i", "-H", "-A", "/dev/" + name) or "{}")
        raw = {a["id"]: a["raw"]["value"] for a in s.get("ata_smart_attributes", {}).get("table", [])}
        serial = s.get("serial_number", name)[-4:]
        bad = raw.get(197, 0) + raw.get(198, 0)
        if not s.get("smart_status", {}).get("passed", True):
            fault = fault or "failing"
        elif bad or raw.get(5):
            fault = fault or f"{bad or raw[5]} bad sectors"
        if raw.get(187):
            old.append(f"{serial} has {raw[187]} old read errors on record.")
        size = s.get("user_capacity", {}).get("bytes", 0) / 1e12
        disks.append({"id": name, "name": serial, "size": f"{size:.0f} TB" if size else "", "temp": s.get("temperature", {}).get("current"),
                      "hours": s.get("power_on_time", {}).get("hours"), "fault": fault})
    pools = []
    for line in run("zpool", "list", "-Hp", "-o", "name,size,alloc,health").splitlines():
        name, size, used, state = line.split("\t")
        pools.append({"name": name, "size": f"{int(size) / 2**40:.1f} TB", "used": int(used) / int(size), "fault": "" if state == "ONLINE" else state.lower()})
    checks = re.findall(r"scrub repaired (\S+) .*?with (\d+) errors on \w+ (\w+)\s+(\d+)", status)
    note = ""
    if checks:
        fixed, errors, month, day = checks[-1]
        clean = fixed == "0B" and errors == "0"
        note = f"Last full check {month} {day} " + ("found nothing to repair." if clean else f"repaired {fixed}, {errors} errors.")
    return {"disks": disks, "pools": pools, "note": " ".join([note, *old]).strip()}


def sectors():
    with open("/proc/diskstats") as f:
        return {p[2]: int(p[5]) + int(p[9]) for p in map(str.split, f) if re.fullmatch(r"sd[a-z]+", p[2])}


before, checked = sectors(), 0
while True:
    if time.time() - checked > 600:
        checked = time.time()
        print(json.dumps({"drives": health()}), flush=True)
    time.sleep(2)
    now = sectors()
    print(json.dumps({"io": {d: round((n - before.get(d, n)) * 512 / 2e6, 2) for d, n in now.items()}}), flush=True)
    before = now
