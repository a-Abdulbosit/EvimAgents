devs=("iPhone 15|ios" "iPhone 15 Plus|ios" "iPhone 15 Pro|ios" "iPhone 15 Pro Max|ios" "iPhone 16|ios" "iPhone 16 Plus|ios" "iPhone 16 Pro|ios" "iPhone 16 Pro Max|ios" "iPhone 16e|ios" "iPhone 17|ios" "iPhone 17 Pro|ios" "iPhone 17 Pro Max|ios" "iPhone 17e|ios" "Galaxy S24|android" "Galaxy A55|android" "Galaxy S9+|android" "Galaxy S8|android" "Galaxy Z Flip 7|android" "Galaxy Z Fold 7 Cover|android" "Galaxy Z Fold 7|android")
mkdir -p out; rm -f out/*
i=0
for d in "${devs[@]}"; do
  n="${d%%|*}"; p="${d##*|}"
  (timeout 300 node flows.js "$n" "$p" 2>&1 | grep -E '^(###|PASS|FAIL|WARN)' > "out/$i.txt") &
  i=$((i+1)); if (( i % 4 == 0 )); then wait; fi
done; wait
cat $(ls out/*.txt | sort -V)
