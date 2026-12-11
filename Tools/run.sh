# usage: bash run.sh [compile-only]  -> compiles, records a demo run, prints in-gate glitches
cd "$(dirname "$0")/.."
L=Logs/Editor.log; D=ClaudeTasks; send() { echo "$2" > $D/t.tmp && mv $D/t.tmp $D/$1.req; }
n=$(wc -l < $L); k=c-$RANDOM; send $k refresh; for i in $(seq 1 120); do [ -f $D/$k.done ] && break; sleep 1; done
for i in $(seq 1 120); do tail -n +$n $L | grep -qE "error CS|Domain Reload Profiling" && break; sleep 1; done
if tail -n +$n $L | grep -q "error CS"; then tail -n +$n $L | grep "error CS" | sort -u | head; exit 1; fi
[ "$1" = compile-only ] && exit 0
sleep 2; n=$(wc -l < $L); k=c-$RANDOM; send $k "Stairs/Record After Run"
for i in $(seq 1 900); do tail -n +$n $L | grep -qE "\[Stairs\] wrote|Exception" && break; sleep 2; done
g=$(tail -n +$n $L | grep -oE "Exception.*|demo-after-climb-[0-9-]+" | head -1); echo "RUN $g"
cd measurements; S=../Tools
grep -E "^stairs:" $g.txt | cut -c1-110
echo "in gate: snaps $(grep -cE '^  snap:.*body in Gated' $g.txt), whips $(grep -cE '^  leg whip:.*body in Gated' $g.txt), clips $(grep -cE '^  clip:.*in GatedStairs' $g.txt)"
grep -E "^  (snap|leg whip|clip):.*(body in |in )GatedStairs" $g.txt | sed -E 's/ \(t [0-9.]+ s\)//; s/body in GatedStairsGate: //' | cut -c1-175
python -I $S/posture.py $g.csv | grep dStairs | cut -c1-110
