# Runs on the machine with the drives, over ssh. Read-only: prints one JSON line when there is something new.
# "io" every 2 seconds (MB/s per disk), "drives" every 10 minutes (health, temperature, pools).
import json, re, subprocess, time


STATES = "ONLINE|DEGRADED|FAULTED|OFFLINE|UNAVAIL|REMOVED|SUSPENDED|AVAIL|INUSE"
# One line of "zpool status" config: name, state, and the read/write/checksum counts that spares don't have.
VDEV = re.compile(rf"^[ \t]+(\S+)[ \t]+({STATES})\b((?:[ \t]+\d[\d.]*[KMGT]?){{3}})?", re.M)
GROUP = re.compile(r"(raidz\d?|mirror|draid\S*|spare|replacing|indirect)-\d+")


def run(*command):
    try:
        done = subprocess.run(command, capture_output=True, text=True, timeout=60)
    except (OSError, subprocess.TimeoutExpired):
        return 1, ""
    return done.returncode, done.stdout


def vdevs(status):
    """What "zpool status -LP" says is wrong: a fault (or "") for each disk, and for each pool."""
    disks, pools = {}, {}
    for block in re.split(r"^\s*pool: ", status, flags=re.M)[1:]:
        pool = block.split()[0]
        errors = re.search(r"^errors: (.*)", block, re.M)
        pools[pool] = "" if errors and errors[1].startswith("No known data errors") else "data errors"
        config = block.partition("config:")[2].partition("errors:")[0]
        for name, state, counts in VDEV.findall(config):
            bad = state not in ("ONLINE", "AVAIL", "INUSE")
            fault = state.lower() if bad else "read errors" if set(counts.split()) - {"0"} else ""
            if name == pool or GROUP.fullmatch(name):
                pools[pool] = pools[pool] or fault
                continue
            # A missing disk is listed by number or by its old /dev/disk path, not as sdX.
            short = re.fullmatch(r"/dev/(sd[a-z]+|nvme\d+n\d+)(?:p?\d+)?", name)
            key = short[1] if short else re.sub(r"-part\d+$", "", name.rsplit("/", 1)[-1])
            disks[key] = disks.get(key) or fault
    return disks, pools


def smart(name, fault, run):
    """One disk's card entry, and its count of old read errors."""
    # "standby,3" leaves a sleeping disk asleep and exits 3, which tells it apart from one that can't be read.
    code, out = run("smartctl", "-j", "-n", "standby,3", "-i", "-H", "-A", "/dev/" + name)
    try:
        s = json.loads(out)
    except json.JSONDecodeError:
        s = {}
    raw = {a["id"]: a["raw"]["value"] for a in s.get("ata_smart_attributes", {}).get("table", [])}
    serial = s.get("serial_number", name)[-4:]
    bad = raw.get(197, 0) + raw.get(198, 0)
    passed = s.get("smart_status", {}).get("passed")
    if passed is False:
        fault = fault or "failing"
    elif bad or raw.get(5):
        fault = fault or f"{bad or raw[5]} bad sectors"
    elif passed is None and code != 3:
        fault = fault or "can't be read"
    size = s.get("user_capacity", {}).get("bytes", 0) / 1e12
    disk = {"id": name, "name": serial, "size": f"{size:.0f} TB" if size else "", "temp": s.get("temperature", {}).get("current"),
            "hours": s.get("power_on_time", {}).get("hours"), "fault": fault}
    return disk, raw.get(187)


def health(run=run, seen=None):
    """seen collects pool names between calls, so that a pool which vanishes is reported."""
    code, status = run("zpool", "status", "-LP")
    faults, troubled = vdevs(status if code == 0 else "")
    disks, old = [], []
    for name, fault in sorted(faults.items(), key=lambda f: (not f[0].startswith("sd"), f[0])):
        if re.fullmatch(r"sd[a-z]+|nvme\d+n\d+", name):
            disk, errors = smart(name, fault, run)
            if errors:
                old.append(f"{disk['name']} has {errors} old read errors on record.")
        else:
            disk = {"id": name, "name": name[-4:], "size": "", "temp": None, "hours": None, "fault": fault or ""}
        # The bays are for the SATA and SAS disks; anything else appears only when something is wrong with it.
        if name.startswith("sd") or disk["fault"]:
            disks.append(disk)
    pools = []
    code, listing = run("zpool", "list", "-Hp", "-o", "name,size,alloc,health")
    for line in listing.splitlines() if code == 0 else []:
        name, size, used, state = line.split("\t")
        size, used = (int(n) if n.isdigit() else 0 for n in (size, used))
        fault = state.lower() if state != "ONLINE" else troubled.get(name, "status unreadable")
        pools.append({"name": name, "size": f"{size / 2**40:.1f} TB", "used": used / size if size else 0, "fault": fault})
    names = {p["name"] for p in pools}
    if seen is not None:
        pools += [{"name": n, "size": "", "used": 0, "fault": "missing"} for n in sorted(seen - names)]
        seen |= names
    if not pools:
        pools.append({"name": "zpool", "size": "", "used": 0, "fault": "no pools read"})
    checks = re.findall(r"scrub repaired (\S+) .*?with (\d+) errors on \w+ (\w+)\s+(\d+)", status)
    note = ""
    if checks:
        # One line for all pools, so a check that found something wins over a later clean one.
        fixed, errors, month, day = next((c for c in checks if c[:2] != ("0B", "0")), checks[-1])
        clean = fixed == "0B" and errors == "0"
        note = f"Last full check {month} {day} " + ("found nothing to repair." if clean else f"repaired {fixed}, {errors} errors.")
    return {"disks": disks, "pools": pools, "note": " ".join([note, *old]).strip()}


def sectors():
    with open("/proc/diskstats") as f:
        return {p[2]: int(p[5]) + int(p[9]) for p in map(str.split, f) if re.fullmatch(r"sd[a-z]+", p[2])}


def main():
    before, checked, seen = sectors(), 0, set()
    while True:
        if time.time() - checked > 600:
            checked = time.time()
            print(json.dumps({"drives": health(seen=seen)}), flush=True)
        time.sleep(2)
        now = sectors()
        print(json.dumps({"io": {d: round((n - before.get(d, n)) * 512 / 2e6, 2) for d, n in now.items()}}), flush=True)
        before = now


if __name__ == "__main__":
    main()
