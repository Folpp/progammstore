import sys
import time

print("stdout:", repr(sys.argv[1:]))
print("stderr: Python fixture is running", file=sys.stderr)
time.sleep(120)
