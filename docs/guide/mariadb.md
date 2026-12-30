# Using MariaDB

[← Back to the README](../../README.md)

Optional. Most people don't need this.

RnHuntarr keeps its data in an SQLite file, `./config/rn-huntarr.db`, unless you point it at a MariaDB server (10.11
and 11.4 are tested; MySQL is not). Two variables switch it over:

| Variable | Value |
|---|---|
| `DB_ENGINE` | `mariadb` (`sqlite`, the default, keeps the file) |
| `DB_CONNECTION_STRING` | e.g. `Server=mariadb;Port=3306;Database=rnhuntarr;User=rnhuntarr;Password=secret` |

Give RnHuntarr a database of its own. It creates the database itself if its user may; otherwise create it first,
with the binary collation RnHuntarr needs (names and paths compare case-sensitively, as in SQLite):

```sql
CREATE DATABASE rnhuntarr CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE USER 'rnhuntarr'@'%' IDENTIFIED BY 'secret';
GRANT ALL PRIVILEGES ON rnhuntarr.* TO 'rnhuntarr'@'%';
```

On start, RnHuntarr waits up to a minute for the server, then sets up the tables. **The first time**, while the
MariaDB database is empty, it copies everything from `rn-huntarr.db` into it (settings, instances, accounts,
history, the library cache), all or nothing, before it starts. From then on it uses only MariaDB. The log shows
`Using MariaDB …` and the Settings page's info line says `database MariaDB`.

- **The copy is one way.** `rn-huntarr.db` is left as it was, as a backup. Turning MariaDB off again goes back to
  that file, without anything that changed since. To copy the file over again later, drop and recreate the MariaDB
  database: a database that already holds RnHuntarr's data is never copied into.
- **If the copy fails**, nothing is kept in MariaDB, the log says which table and why, and RnHuntarr stops; the next
  start tries again. A large library cache row may need a bigger `max_allowed_packet` on the server (e.g.
  `--max-allowed-packet=64M`).
- **`./config` is still needed**: logs and the keys that keep you signed in live there.
- **If MariaDB goes away later** (a restart, an update), RnHuntarr keeps running, says that it can't reach its database,
  and carries on once it is back.
- The password in `DB_CONNECTION_STRING` is never logged.

[`docker-compose.yml`](../../docker-compose.yml) has a commented-out MariaDB service to start from.
