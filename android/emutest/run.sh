#!/bin/bash
# 在模擬器裡真的跑四格：同時開、點擊、關掉重開登入還在、系統有沒有把 App 收掉
P=com.tpc.griddeck; O=out; mkdir -p $O
python3 android/emutest/server.py >> $O/server.log 2>/dev/null &
adb root; sleep 5; adb wait-for-device; adb shell settings put global hide_error_dialogs 1; adb shell am force-stop com.google.android.apps.nexuslauncher; adb shell am broadcast -a android.intent.action.CLOSE_SYSTEM_DIALOGS >/dev/null; sleep 20
adb shell wm size 1280x800; adb shell wm density 160
adb logcat -G 16M; adb logcat -c
adb install -r -g android/app/build/outputs/apk/release/app-release.apk
adb shell appops set $P SYSTEM_ALERT_WINDOW allow
adb shell dumpsys deviceidle whitelist +$P
D=/data/data/$P/files/data
putstate() { # mode cycles zooms
python3 - "$1" "$2" "$3" "$4" "${5:-2}" "${6:-2}" "${7:-100}" "${8:-1}" > st.json <<'PY'
import json,sys
acc=[{"id":f"{i:03}","label":f"{i:03}","profile":f"acc{i:03}","count":0,"on":True,"url":"","hour":{"h":"","n":0}} for i in range(1,int(sys.argv[5])*int(sys.argv[6])+1)]
print(json.dumps({"v":2,"layout":{"cols":int(sys.argv[5]),"rows":int(sys.argv[6]),"gap":2},"accounts":acc,"url":"http://10.0.2.2:8000/","urls":[],"desktop":True,"engine":"gecko",
 "steps":[{"name":"t","mode":"repeat","dx":100,"dy":100,"dx2":0,"dy2":0,"count":int(sys.argv[7]) if len(sys.argv)>7 else 100,"interval":0.08,"hold":1,"pre":0,"post":0,"enabled":True}],
 "mode":sys.argv[1],"rounds":1,"cycles":int(sys.argv[2]),"switchGap":1,"settle":2,"shuffle":True,"autoRotate":True,"memSave":False,"refreshTaps":0,"autoPlay":sys.argv[8]!="0","autoOpen":True,"openGap":1,"batch":0,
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

adb shell settings put global hide_error_dialogs 1
stack() { for i in $(adb shell pidof $P); do adb shell debuggerd -b $i > stk.txt; echo "=== STACK $1"; awk 'BEGIN{RS="";} /RenderThread|"com.tpc.griddeck"|om.tpc.griddeck|Chrome_InProcGp|hwuiTask/' stk.txt | cut -c1-170 | head -110; done; }
tap() { adb shell input tap $1 $2; sleep ${3:-2}; }
ev() { adb shell input motionevent $1 $2 $3; }
adb shell settings put secure show_ime_with_hard_keyboard 1
vid() { echo "@@ $1"; tail -8 $O/server.log | grep -o "EV [0-9]* .*\"hits\":[0-9]*" ; }
echo "##### 1 影片關：用手點還能播"
putstate all 1 '{}' 0 2 1 30 0; start; sleep 45; tap 30 300 1; tap 620 745 12; vid "用手點第一格右下角的播放：第一格 PLAYING"
tap 794 50 5; tap 567 171 4; shot perf
echo "##### 2 小窗轉直向"
stopapp; adb shell settings put system accelerometer_rotation 0; adb shell settings put system user_rotation 0
putstate all 3 '{}' 0 2 1 100 0; start; sleep 40; tap 133 50 6; adb shell input keyevent HOME; sleep 8; shot mini0
adb shell dumpsys window windows | grep -E "Window #.*griddeck|frame=" | grep -A1 griddeck | grep -v "^--" | head -8
adb shell input swipe 120 145 1000 445 800; sleep 4; shot mini_right
adb shell settings put system user_rotation 1; sleep 10; shot portrait
vid "直向還在點"
adb shell settings put system user_rotation 0; sleep 10; shot back; vid "轉回來"
info end 80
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
