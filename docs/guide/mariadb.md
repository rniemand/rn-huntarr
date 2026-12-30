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

## Backups

**Settings → General → Download backup** and the **Back up RnHuntarr** schedule work as they do without MariaDB: a zip with
all of RnHuntarr's data as an `rn-huntarr.db`, and the keys that keep you signed in.

To put one back, use **Restore backup** there, or **Restore** at a saved one. Any RnHuntarr backup works, also one made without MariaDB.
RnHuntarr stops, and replaces everything in its MariaDB database as it starts again; with a lot of data that takes some minutes. If it
fails, nothing is changed, and Home says why. Your data from before is saved in `./config/backups` first.

If RnHuntarr doesn't start, or to go back to an older version with its `before-update-to-….zip`, restore by hand:

1. Stop RnHuntarr.
2. In `./config`, move `rn-huntarr.db`, `rn-huntarr.db-wal` and `rn-huntarr.db-shm` away if they are there, then unzip the backup into it.
3. Empty the MariaDB database: `DROP DATABASE rnhuntarr;` and create it again as above. **This deletes what is in it now.**
4. Start RnHuntarr, in the version you want. It copies the backup into MariaDB, as it did the first time.

[`docker-compose.yml`](../../docker-compose.yml) has a commented-out MariaDB service to start from.
