import json, pathlib, sys, unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import drives

HEAD = """  pool: {pool}
 state: {state}
  scan: scrub repaired 0B in 01:00:00 with {scrub} errors on Sun Jan  4 01:00:00 2026
config:

\tNAME STATE READ WRITE CKSUM
\t{pool} {state} 0 0 0
\t  raidz1-0 {state} 0 0 0
"""


def status(*leaves, pool="alpha", state="ONLINE", scrub=0, errors="No known data errors"):
    body = "".join(f"\t    {leaf}\n" for leaf in leaves)
    return HEAD.format(pool=pool, state=state, scrub=scrub) + body + f"\nerrors: {errors}\n\n"


def smart(passed=True, attributes=(), messages=()):
    s = {"serial_number": "SAMPLE0001", "smartctl": {"messages": [{"string": m} for m in messages]},
         "ata_smart_attributes": {"table": [{"id": i, "raw": {"value": v}} for i, v in attributes]}}
    if passed is not None:
        s["smart_status"] = {"passed": passed}
    return json.dumps(s)


def health(text, readings={}, listing="alpha\t4000\t1000\tONLINE\n", seen=None, codes={}):
    def run(*command):
        if command[0] == "smartctl":
            return 0, readings.get(command[-1][5:], smart())
        return codes.get(command[1], 0), text if command[1] == "status" else listing
    return drives.health(run, seen)


def faults(result):
    return {d["id"]: d["fault"] for d in result["disks"]}


class Health(unittest.TestCase):
    def test_all_well(self):
        result = health(status("/dev/sda1 ONLINE 0 0 0"))
        self.assertEqual({"sda": ""}, faults(result))
        self.assertEqual("", result["pools"][0]["fault"])

    def test_missing_disks_are_shown(self):
        result = health(status("1234567890123456789 UNAVAIL 0 0 0  was /dev/sdb1",
                               "/dev/disk/by-id/ata-MODEL_SERIAL9999-part1 REMOVED 0 0 0", state="DEGRADED"))
        self.assertEqual({"1234567890123456789": "unavail", "ata-MODEL_SERIAL9999": "removed"}, faults(result))

    def test_a_later_partition_does_not_clear_a_fault(self):
        self.assertEqual({"sda": "faulted"}, faults(health(status("/dev/sda1 FAULTED 0 0 0", "/dev/sda2 ONLINE 0 0 0"))))

    def test_spares_and_error_counts(self):
        result = health(status("/dev/sda1 ONLINE 0 0 1.2K") + "\t  spares\n\t    /dev/sdb1 AVAIL\n")
        self.assertEqual("read errors", faults(result)["sda"])
        result = health(status("/dev/sda1 ONLINE 0 0 0", "/dev/sdb1 UNAVAIL   cannot open"))
        self.assertEqual("unavail", faults(result)["sdb"])

    def test_nvme_only_appears_when_wrong(self):
        text = status("/dev/nvme0n1p1 ONLINE 0 0 0")
        self.assertEqual({}, faults(health(text)))
        self.assertEqual({"nvme0n1": "failing"}, faults(health(text, {"nvme0n1": smart(passed=False)})))

    def test_smart(self):
        text = status("/dev/sda1 ONLINE 0 0 0")
        for reading, fault in [
            ("", "can't be read"),
            (smart(None, messages=["Smartctl open device: /dev/sda failed: No such device"]), "can't be read"),
            (smart(None, messages=["Device is in STANDBY mode, exit(2)"]), ""),
            (smart(False), "failing"),
            (smart(attributes=[(197, 3)]), "3 bad sectors"),
        ]:
            self.assertEqual(fault, faults(health(text, {"sda": reading}))["sda"], reading)

    def test_pool_states(self):
        for state in ["DEGRADED", "FAULTED", "SUSPENDED", "UNAVAIL"]:
            listing = f"alpha\t-\t-\t{state}\n"
            self.assertEqual(state.lower(), health(status(state=state), listing=listing)["pools"][0]["fault"])

    def test_data_errors_on_an_online_pool(self):
        result = health(status(errors="2 data errors, use '-v' for a list"))
        self.assertEqual("data errors", result["pools"][0]["fault"])

    def test_unreadable_zpool_is_not_healthy(self):
        self.assertEqual("no pools read", health("", codes={"status": 1, "list": 1})["pools"][0]["fault"])
        self.assertEqual("status unreadable", health("", codes={"status": 1})["pools"][0]["fault"])

    def test_a_vanished_pool_is_reported(self):
        seen = set()
        health(status(), seen=seen)
        result = health("", listing="", seen=seen)
        self.assertEqual([("alpha", "missing")], [(p["name"], p["fault"]) for p in result["pools"]])

    def test_a_bad_scrub_is_not_hidden_by_a_later_clean_one(self):
        result = health(status(scrub=4) + status(pool="beta"))
        self.assertIn("4 errors", result["note"])


if __name__ == "__main__":
    unittest.main()
