#!/usr/bin/env bash
# Runs the release scripts against fake commands, because a rollback that is only tried when it is needed may not work.
set -euo pipefail
cd "$(dirname "$0")/.."
fakes=$(mktemp --directory)
trap 'rm -r "$fakes"' EXIT

cat > "$fakes/fake" <<'FAKE'
#!/usr/bin/env bash
all=$*
case "$(basename "$0") $*" in
  "az deployment"*) [[ $DEPLOYS == yes ]] && echo '{"linksUrl":{"value":"https://links"}}' ;;
  "az containerapp show"*latestRevisionName*) echo new ;;
  "az containerapp show"*) echo /app ;;
  "az containerapp revision show"*active*) echo "$ACTIVE" ;;
  "az containerapp revision show"*) echo new.example ;;
  "az containerapp revision list"*"!= 'new'"*) echo "old leftover" ;;
  "az containerapp revision list"*"!= 'old'"*) echo "new leftover" ;;
  "az containerapp revision "*activate*) [[ "$*" =~ revision\ (activate|deactivate).*--revision\ ([a-z]+) ]] &&
    echo "${BASH_REMATCH[1]} ${BASH_REMATCH[2]}" >> "$LOG" ;;
  "az monitor"*5xx*) echo "$ERRORS" ;;
  "az monitor"*) echo "$TOTAL" ;;
  "az containerapp ingress traffic set"*) echo "${all##*--revision-weight }" >> "$LOG" ;;
  "curl "*/api/links*) echo '{"code":"abc"}' ;;
  "curl "*--write-out*) echo "$ANSWER" ;;
  "curl "* | "sleep "*) ;;
  "npm "*) exit "$TESTS" ;;
  *) echo "Unexpected: $(basename "$0") $*" >&2; exit 99 ;;
esac
FAKE
chmod +x "$fakes/fake"
for command in az curl npm sleep; do ln -s fake "$fakes/$command"; done

expect() {
  local name=$1 result=$2 steps=$3 actual=success
  export LOG=$fakes/log
  : > "$LOG"
  if ! PATH="$fakes:$PATH" infra/roll-out.sh abc "$SERVING" > "$fakes/output" 2>&1; then
    actual=failure
    PATH="$fakes:$PATH" infra/give-traffic.sh "$SERVING" >> "$fakes/output" 2>&1
  fi
  if [[ $actual != "$result" || $(paste --serial --delimiters ',' "$LOG") != "$steps" ]]; then
    echo "FAILED: $name ended in $actual with these steps:"
    cat "$LOG" "$fakes/output"
    exit 1
  fi
  echo "passed: $name"
}

export SERVING=old DEPLOYS=yes ACTIVE=true TOTAL=1000.0 ERRORS=10.0 TESTS=0 ANSWER="302 https://example.com/"
finished="new=100,deactivate old,deactivate leftover"
undone="old=100,deactivate new,deactivate leftover"
expect "a good release gets all traffic" success "old=90 new=10,old=0 new=100,$finished"
SERVING='' expect "the first release has nothing to replace" success "$finished"
SERVING=new expect "an unchanged release moves no traffic" success "$finished"
ACTIVE=false expect "a stopped release can be tried again" success "activate new,old=90 new=10,old=0 new=100,$finished"
DEPLOYS=no expect "a failed deployment leaves nothing running" failure "$undone"
ANSWER="503 " expect "a release that does not redirect gets no traffic" failure "$undone"
ERRORS=11.0 expect "a release with errors is taken back" failure "old=90 new=10,$undone"
TOTAL=0 ERRORS=0 expect "a release without measurements is taken back" failure "old=90 new=10,$undone"
TESTS=1 expect "a release that fails the last test is taken back" failure "old=90 new=10,old=0 new=100,$undone"
