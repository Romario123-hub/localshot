#!/bin/bash
# Выпустить релиз LocalShot на GitHub.
#   tools/release.sh 2.1.0 /путь/к/LocalShot-Setup.exe
# Что делает: проверяет версию в Program.cs и раздел в CHANGELOG.md, ставит метку v2.1.0 в Forgejo,
# ждёт, пока push-зеркало отвезёт её на GitHub, создаёт там релиз и прикладывает установщик.
# Токен GitHub (fine-grained, Contents: Read and write) — в ~/.config/github/token, кладётся ~/bin/github-token-set.
set -euo pipefail
VER="${1:?версия, например 2.1.0}"
EXE="${2:?путь к LocalShot-Setup.exe}"
GH_REPO="Romario123-hub/localshot"
FJ_API="http://192.168.0.10:3000/api/v1/repos/personal/localshot"
TOKEN_FILE="${GITHUB_TOKEN_FILE:-$HOME/.config/github/token}"
TAG="v$VER"
die() { echo "Ошибка: $*" >&2; exit 1; }

cd "$(dirname "$0")/.."
[ -s "$TOKEN_FILE" ] || die "нет токена GitHub в $TOKEN_FILE (запустите ~/bin/github-token-set)"
[ -s "$EXE" ] || die "нет файла $EXE"
grep -q "AssemblyVersion(\"$VER.0\")" Program.cs || die "в Program.cs не версия $VER.0"
NOTES=$(awk -v v="## $VER" '$0==v{f=1;next} /^## /{f=0} f' CHANGELOG.md | sed -e '/./,$!d')
[ -n "$NOTES" ] || die "в CHANGELOG.md нет раздела ## $VER"
[ -z "$(git status --porcelain)" ] || die "есть незакоммиченные изменения"
git fetch -q origin
[ "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" ] || die "HEAD не совпадает с origin/main — сначала git push/pull"

gh() { # gh МЕТОД URL [curl-аргументы...] — токен идёт через stdin-конфиг, не в командной строке
  local method="$1" url="$2"; shift 2
  printf 'header = "Authorization: Bearer %s"\n' "$(tr -d '\r\n' < "$TOKEN_FILE")" |
    curl -sS -K - -X "$method" -H "Accept: application/vnd.github+json" "$@" "$url"
}

if gh GET "https://api.github.com/repos/$GH_REPO/releases/tags/$TAG" | grep -q '"html_url"'; then
  die "релиз $TAG на GitHub уже есть"
fi

if ! git rev-parse -q --verify "refs/tags/$TAG" >/dev/null; then
  git tag -a "$TAG" -m "LocalShot $VER"
  git push -q origin "$TAG"
  echo "Метка $TAG отправлена в Forgejo"
fi

# Подтолкнуть push-зеркало (токен Forgejo — из ~/.git-credentials).
FJ_TOKEN=$(grep -m1 '192.168.0.10' ~/.git-credentials | sed -E 's#^https?://[^:]*:([^@]*)@.*#\1#')
printf 'header = "Authorization: token %s"\n' "$FJ_TOKEN" | curl -sS -K - -X POST "$FJ_API/push_mirrors-sync" >/dev/null || true

echo -n "Жду $TAG на GitHub"
for i in $(seq 1 60); do
  if gh GET "https://api.github.com/repos/$GH_REPO/git/ref/tags/$TAG" | grep -q '"ref"'; then echo " — есть"; break; fi
  [ "$i" = 60 ] && { echo; die "метка не доехала до GitHub за 5 минут — проверьте зеркало в Forgejo"; }
  echo -n "."; sleep 5
done

BODY=$(NOTES="$NOTES" TAG="$TAG" VER="$VER" python3 -c 'import json,os
notes = os.environ["NOTES"].strip() + "\n\n**Установка:** скачайте `LocalShot-Setup.exe` ниже и запустите. Обновление ставится поверх старой версии.\nWindows может предупредить, что издатель неизвестен (программа не подписана): «Подробнее» → «Выполнить в любом случае»."
print(json.dumps({"tag_name": os.environ["TAG"], "name": "LocalShot " + os.environ["VER"], "body": notes, "draft": False, "prerelease": False}))')
RESP=$(gh POST "https://api.github.com/repos/$GH_REPO/releases" -H "Content-Type: application/json" --data-binary "$BODY")
ID=$(echo "$RESP" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("id",""))')
[ -n "$ID" ] || die "GitHub не создал релиз: $(echo "$RESP" | head -c 400)"

ASSET="LocalShot-Setup-$VER.exe"
UP=$(gh POST "https://uploads.github.com/repos/$GH_REPO/releases/$ID/assets?name=$ASSET" \
  -H "Content-Type: application/vnd.microsoft.portable-executable" --data-binary @"$EXE")
echo "$UP" | grep -q '"browser_download_url"' || die "установщик не загрузился: $(echo "$UP" | head -c 400)"
echo "$RESP" | python3 -c 'import json,sys; print("Готово:", json.load(sys.stdin)["html_url"])'
