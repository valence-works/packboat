# Creates the databases of one application, each with a login that owns it and has the same name. It runs inside the
# environment, because nothing else reaches the server. Running it again changes nothing, except that every login gets the
# password of the release that is about to start.
# DATABASES holds the names, and PASSWORD_<name> the passwords. A name contains only a-z, 0-9 and _.
set -eu
if [ -n "${IDENTITY_ENDPOINT:-}" ]; then
  PGPASSWORD=$(wget -qO- --header "X-IDENTITY-HEADER: $IDENTITY_HEADER" \
    "$IDENTITY_ENDPOINT?api-version=2019-08-01&resource=https%3A%2F%2Fossrdbms-aad.database.windows.net&client_id=$CLIENT_ID" |
    sed -n 's/.*"access_token" *: *"\([^"]*\)".*/\1/p')
  export PGPASSWORD
fi
for name in $DATABASES; do
  psql -X -q -v ON_ERROR_STOP=1 -d postgres -v name="$name" -v variable="PASSWORD_$name" <<'SQL'
SET client_min_messages = warning;
\getenv password :variable
SELECT format('CREATE ROLE %I LOGIN', :'name') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'name') \gexec
ALTER ROLE :"name" PASSWORD :'password';
-- Azure's administrator is no superuser, so it can only hand a database to a role that it belongs to.
GRANT :"name" TO CURRENT_USER;
SELECT format('CREATE DATABASE %I OWNER %I', :'name', :'name') WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'name') \gexec
REVOKE ALL ON DATABASE :"name" FROM PUBLIC;
-- Normally the owner of a database may create tables in it. On Azure the schema belongs to the administrators instead.
\connect :"name"
GRANT ALL ON SCHEMA public TO :"name";
SQL
done
