#!/bin/bash
# 在模擬器裡真的跑四格：同時開、點擊、關掉重開登入還在、系統有沒有把 App 收掉
P=com.tpc.griddeck; O=out; mkdir -p $O
python3 android/emutest/server.py >> $O/server.log 2>/dev/null &
adb root; sleep 5; adb wait-for-device
adb shell wm size 1280x800; adb shell wm density 160
adb logcat -G 16M; adb logcat -c
adb install -r -g android/app/build/outputs/apk/release/app-release.apk
adb shell appops set $P SYSTEM_ALERT_WINDOW allow
adb shell dumpsys deviceidle whitelist +$P
D=/data/data/$P/files/data
putstate() { # mode cycles zooms
python3 - "$1" "$2" "$3" "$4" > st.json <<'PY'
import json,sys
acc=[{"id":f"{i:03}","label":f"{i:03}","profile":f"acc{i:03}","count":0,"on":True,"url":"","hour":{"h":"","n":0}} for i in range(1,5)]
print(json.dumps({"v":2,"layout":{"cols":2,"rows":2,"gap":2},"accounts":acc,"url":"http://10.0.2.2:8000/","urls":[],"desktop":True,"engine":"gecko",
 "steps":[{"name":"t","mode":"repeat","dx":100,"dy":100,"dx2":0,"dy2":0,"count":100,"interval":0.08,"hold":1,"pre":0,"post":0,"enabled":True}],
 "mode":sys.argv[1],"rounds":1,"cycles":int(sys.argv[2]),"switchGap":1,"settle":2,"shuffle":True,"autoRotate":True,"memSave":False,"batch":0,
 "autoResume":sys.argv[4]=="1","wasRunning":sys.argv[4]=="1","keepScreen":True,"lockGrid":True,"zooms":json.loads(sys.argv[3])}))
PY
adb shell mkdir -p $D; adb push st.json $D/state >/dev/null
U=$(adb shell stat -c %u /data/data/$P | tr -d '\r'); adb shell chown -R $U:$U /data/data/$P/files; adb shell restorecon -R /data/data/$P/files
}
pip install -q --break-system-packages pillow 2>/dev/null
shot() { # 截圖縮小後直接印在執行記錄裡
adb exec-out screencap -p > $O/$1.png
python3 -c "
import base64,io,sys
from PIL import Image
i=Image.open('$O/$1.png').convert('RGB'); i.thumbnail((1100,1100)); b=io.BytesIO(); i.save(b,'JPEG',quality=50)
t=base64.b64encode(b.getvalue()).decode()
for k in range(0,len(t),4000): print('IMG:$1:'+t[k:k+4000])"
}
info() { echo "== $1 $(date +%T)"; adb shell "ps -A -o PID,RSS,NAME | grep $P"; adb shell "dumpsys meminfo | grep -E 'Total RAM|Free RAM'"; adb shell "cat /data/data/$P/files/logs/*.log" | tail -${2:-25}; }
start() { adb shell am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n $P/.MainActivity | tail -2; }
stopapp() { adb shell am force-stop $P; sleep 3; }

echo "##### 1 四格同時打開 90 秒"
putstate all 1 '{"0":1.5,"1":0.5,"2":2}' 0; start; for i in 1 2 3; do sleep 30; shot open$i; done; info open 60
echo "##### 2 關掉重開，登入要還在；同時點 100 下"
stopapp; echo "--RESTART--" >> $O/server.log
putstate all 1 '{"0":1.5,"1":0.5,"2":2}' 1; start; sleep 75; shot all; info all
echo "##### 3 一格一輪"
stopapp; echo "--TURN--" >> $O/server.log
putstate turn 1 '{"0":1.5,"1":0.5,"2":2}' 1; start; sleep 90; shot turn; info turn
echo "##### 4 執行中直接按上方的暫停、再按設定"
stopapp; echo "--TAP--" >> $O/server.log
putstate all 5 '{"0":1.5,"1":0.5,"2":2}' 1; start; sleep 50
adb shell input tap 960 250; sleep 3; shot cellmenu; adb shell input keyevent BACK; sleep 3
adb shell input tap 230 50; sleep 4; shot paused
adb shell input tap 794 50; sleep 4; shot settings
adb shell input keyevent BACK; sleep 3; shot back
adb shell input keyevent HOME; sleep 6; shot home
info end 40
echo "##### 結束原因"; adb shell dumpsys activity exit-info $P | grep -E "reason=|process=|description" | head -60
adb logcat -d > $O/logcat.txt
echo "BUSY 次數: $(grep -c 'belongs to a different GeckoRuntime' $O/logcat.txt)"
grep -E "GPU process|FATAL|AndroidRuntime|Too many Binders|Excessive|has died|tombstone" $O/logcat.txt | grep -v "CCTFlat\|tombstoned:\|Calling main entry\|VM exiting\|START com.android" | head -40
echo "##### 沒回應紀錄"; for f in $(adb shell ls -t /data/anr | tr -d '\r' | head -4); do echo "-- $f"; adb shell "grep -E '^(Subject|Cmd line)' /data/anr/$f | head -3; grep -A14 '\"main\" prio' /data/anr/$f | head -16"; done
echo "##### 網站收到的"; grep -E "LOAD|--" $O/server.log; python3 - $O/server.log <<'PY'
import sys
l={}
for x in open(sys.argv[1]):
    if x.startswith('--'): print(*l.values(),x,sep='\n'); l={}
    elif ' EV ' in x: l[x.split()[2]]=x.strip()[:200]
print(*l.values(),sep='\n')
PY
exit 0
