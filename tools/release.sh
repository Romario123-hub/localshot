#!/bin/bash
# Выпустить релиз LocalShot:  tools/release.sh 2.1.0 /путь/к/LocalShot-Setup.exe
# 1) создаёт релиз vX.Y.Z в Forgejo с установщиком и описанием из CHANGELOG.md;
# 2) на время выпуска раздаёт установщик по случайной ссылке в домашней сети и запускает задание
#    .forgejo/workflows/github-release.yml, которое копирует релиз на GitHub (секрет GH_RELEASE_TOKEN);
# 3) ждёт файл на GitHub и закрывает раздачу. Повторный запуск для той же версии доделывает недоделанное.
set -euo pipefail
VER="${1:?версия, например 2.1.0}"
EXE="${2:?путь к LocalShot-Setup.exe}"
FJ="http://192.168.0.10:3000"
API="$FJ/api/v1/repos/personal/localshot"
GH_REPO="Romario123-hub/localshot"
TAG="v$VER"
ASSET="LocalShot-Setup-$VER.exe"
PORT=18997
die() { echo "Ошибка: $*" >&2; exit 1; }

cd "$(dirname "$0")/.."
[ -s "$EXE" ] || die "нет файла $EXE"
grep -q "AssemblyVersion(\"$VER.0\")" Program.cs || die "в Program.cs не версия $VER.0"
NOTES=$(awk -v v="## $VER" '$0==v{f=1;next} /^## /{f=0} f' CHANGELOG.md | sed -e '/./,$!d')
[ -n "$NOTES" ] || die "в CHANGELOG.md нет раздела ## $VER"
[ -z "$(git status --porcelain)" ] || die "есть незакоммиченные изменения"
git fetch -q origin
[ "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" ] || die "HEAD не совпадает с origin/main — сначала git push/pull"

TOKEN=$(grep -m1 '192.168.0.10' ~/.git-credentials | sed -E 's#^https?://[^:]*:([^@]*)@.*#\1#')
fj() { local method="$1" url="$2"; shift 2
  printf 'header = "Authorization: token %s"\n' "$TOKEN" | curl -sS -K - -X "$method" "$@" "$url"; }
gh_has_asset() { curl -s "https://api.github.com/repos/$GH_REPO/releases/tags/$TAG" | grep -q "\"name\": \"$ASSET\""; }

if gh_has_asset; then echo "На GitHub уже есть $TAG с $ASSET — делать нечего."; exit 0; fi

# 1. Релиз в Forgejo
if fj GET "$API/releases/tags/$TAG" | grep -q '"id"'; then
  echo "Релиз $TAG в Forgejo уже есть"
else
  BODY=$(NOTES="$NOTES" TAG="$TAG" VER="$VER" ASSET="$ASSET" SHA="$(git rev-parse HEAD)" python3 -c 'import json,os
notes = os.environ["NOTES"].strip() + "\n\n**Установка и обновление:** скачайте `" + os.environ["ASSET"] + "` ниже и запустите — новая версия ставится поверх старой.\nWindows может предупредить, что издатель неизвестен (программа не подписана): «Подробнее» → «Выполнить в любом случае»."
print(json.dumps({"tag_name": os.environ["TAG"], "target_commitish": os.environ["SHA"], "name": "LocalShot " + os.environ["VER"], "body": notes, "draft": True}))')
  REL=$(fj POST "$API/releases" -H "Content-Type: application/json" --data-binary "$BODY")
  ID=$(echo "$REL" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("id",""))')
  [ -n "$ID" ] || die "Forgejo не создал релиз: $(echo "$REL" | head -c 400)"
  fj POST "$API/releases/$ID/assets?name=$ASSET" -F "attachment=@$EXE" | grep -q '"uuid"' \
    || die "установщик не загрузился (черновик релиза $ID остался в Forgejo)"
  fj PATCH "$API/releases/$ID" -H "Content-Type: application/json" --data '{"draft": false}' >/dev/null
  echo "Релиз в Forgejo: $FJ/personal/localshot/releases/tag/$TAG"
fi

# 2. Временная раздача установщика и запуск задания
SERVE=$(mktemp -d); KEY=$(openssl rand -hex 16)
mkdir -p "$SERVE/$KEY"; cp "$EXE" "$SERVE/$KEY/$ASSET"; chmod -R go+rX "$SERVE"
( cd "$SERVE" && exec timeout 600 python3 -m http.server "$PORT" --bind 192.168.0.10 >/dev/null 2>&1 ) &
SRV=$!
trap 'kill $SRV 2>/dev/null || true; rm -rf "$SERVE"' EXIT
sleep 1
INPUTS=$(TAG="$TAG" URL="http://192.168.0.10:$PORT/$KEY/$ASSET" python3 -c 'import json,os; print(json.dumps({"ref":"main","inputs":{"tag":os.environ["TAG"],"file_url":os.environ["URL"]}}))')
code=$(printf 'header = "Authorization: token %s"\n' "$TOKEN" | curl -sS -K - -o /dev/null -w '%{http_code}' -X POST \
  -H "Content-Type: application/json" --data "$INPUTS" "$API/actions/workflows/github-release.yml/dispatches")
[ "$code" = 204 ] || die "задание не запустилось (HTTP $code)"

# 3. Ждём файл на GitHub
echo -n "Копирую на GitHub"
for i in $(seq 1 60); do
  if gh_has_asset; then echo " — готово"; echo "https://github.com/$GH_REPO/releases/tag/$TAG"; exit 0; fi
  echo -n "."; sleep 5
done
echo; die "за 5 минут релиз на GitHub не появился — журнал: $FJ/personal/localshot/actions"
