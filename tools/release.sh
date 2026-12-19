#!/bin/bash
# Выпустить релиз LocalShot:  tools/release.sh 2.1.0 /путь/к/LocalShot-Setup.exe
# Создаёт релиз vX.Y.Z в Forgejo с установщиком и описанием из CHANGELOG.md. При публикации
# Forgejo сам копирует его на GitHub (.forgejo/workflows/github-release.yml, секрет GH_RELEASE_TOKEN).
set -euo pipefail
VER="${1:?версия, например 2.1.0}"
EXE="${2:?путь к LocalShot-Setup.exe}"
API="http://192.168.0.10:3000/api/v1/repos/personal/localshot"
TAG="v$VER"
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

fj GET "$API/releases/tags/$TAG" | grep -q '"id"' && die "релиз $TAG в Forgejo уже есть"

BODY=$(NOTES="$NOTES" TAG="$TAG" VER="$VER" SHA="$(git rev-parse HEAD)" python3 -c 'import json,os
notes = os.environ["NOTES"].strip() + "\n\n**Установка и обновление:** скачайте `LocalShot-Setup-" + os.environ["VER"] + ".exe` ниже и запустите — новая версия ставится поверх старой.\nWindows может предупредить, что издатель неизвестен (программа не подписана): «Подробнее» → «Выполнить в любом случае»."
print(json.dumps({"tag_name": os.environ["TAG"], "target_commitish": os.environ["SHA"], "name": "LocalShot " + os.environ["VER"], "body": notes, "draft": True}))')
REL=$(fj POST "$API/releases" -H "Content-Type: application/json" --data-binary "$BODY")
ID=$(echo "$REL" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("id",""))')
[ -n "$ID" ] || die "Forgejo не создал релиз: $(echo "$REL" | head -c 400)"

fj POST "$API/releases/$ID/assets?name=LocalShot-Setup-$VER.exe" -F "attachment=@$EXE" | grep -q '"uuid"' \
  || die "установщик не загрузился (черновик релиза $ID остался в Forgejo)"
# Тот же файл — в пакет localshot: из него его берёт задание, копирующее релиз на GitHub
# (вложения релиза токену задания недоступны). 201 — загружен, 409 — уже был.
PKG="http://192.168.0.10:3000/api/packages/personal/generic/localshot/$VER/LocalShot-Setup-$VER.exe"
code=$(printf 'header = "Authorization: token %s"\n' "$TOKEN" | curl -sS -K - -o /dev/null -w '%{http_code}' -X PUT --upload-file "$EXE" "$PKG")
case "$code" in 201|409) ;; *) die "файл не загрузился в пакет localshot (HTTP $code)";; esac
fj POST "http://192.168.0.10:3000/api/v1/packages/personal/generic/localshot/-/link/localshot" >/dev/null || true
fj PATCH "$API/releases/$ID" -H "Content-Type: application/json" --data '{"draft": false}' >/dev/null
echo "Опубликовано в Forgejo: http://192.168.0.10:3000/personal/localshot/releases/tag/$TAG"
echo "Копия на GitHub появится через ~1 мин: https://github.com/Romario123-hub/localshot/releases/tag/$TAG"
echo "Ход задания: http://192.168.0.10:3000/personal/localshot/actions"
