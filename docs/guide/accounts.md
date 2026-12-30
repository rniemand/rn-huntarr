# Accounts and security

[← Back to the README](../../README.md)

## Who has to sign in

You choose this at setup, and can change it under **Settings → Security**.

| Mode | Use it when |
|---|---|
| **Login** (recommended) | Everyone signs in. Needed for more than one account. |
| **Local bypass** | No sign-in from your home network; anyone else signs in. |
| **No login** | RnHuntarr sits behind a reverse proxy that does its own sign-in (Authelia, Authentik, …). |

Turn on **two-factor** sign-in with any authenticator app at setup, or later on the **Account** page. That's also where you change
your user name and password. Save the **recovery codes** you get then: each signs you in once when you don't have your phone. Turned it on before
there were any? Make them on the Account page, under **Two-factor**.

- **Passkeys:** add one under **Account → Passkeys** to sign in with your fingerprint, face or device PIN, without password or code. It needs an https
  address, and works only at the address where you added it.
- **On a TV:** choose **Sign in with a phone** there. Scan the code it shows, or open `/tv` at your RnHuntarr address on your phone and type it. Then let the TV in; an admin's account asks for the password first.
- **Devices** on the same page shows where you are signed in, and signs out one of them or all the others. A phone that gets messages keeps getting them.
  When your account is used in a browser for the first time, you get a message. If it wasn't you, sign it out there and change your password.
- **Forgot your password?** Ask an admin. Under **Users → Reset password** they choose **Make a link instead** and send it to you; you choose a new password with it. It works once, for a day. Passkeys have to be added again.

## Accounts for other people

Give family or friends their own sign-in, to play your music, shows and movies and nothing else. An admin does that
under **Configuration → Users**, in one of two ways:

- **Invite** makes a link to send. The person who opens it chooses their own name and password and is signed in. It works once, for 7 days unless
  you choose otherwise, and you can withdraw it until then. Send it only to the person it is for: whoever opens it first gets the account.
  If you use RnHuntarr at another address than they do, set **Settings → Notifications → Public URL** first.
- **Add user** makes the account at once, with a name, a role and a first password that they must change when they first sign in. Use this for another admin.

| Role | Can |
|---|---|
| **User** | Play and download everything in [My Media](video.md), fetch a missing subtitle while watching, and ask for movies and shows. No settings, no apps, no deleting. |
| **Admin** | Everything, like you. |

- Everyone has their own likes, playlists, ratings, watch progress and My List. Playlists and lists can be shared, with everyone or with chosen people.
- **Requests:** someone asks for a movie, show, artist or album under **My Media → Requests**. You see a number beside My Media, and approve (choosing the quality) or decline, with a reason if you like. When several ask for the same, one answer does for all. A [notification](dashboard.md#notifications) can tell you.
  Changed your mind? A declined one has **Approve anyway**, for everyone who asked.
  **Answer several** does more at once, and the message on your device has **Approve** and **Decline** (not on iPhones and iPads). Both use the quality and folder you chose last.
  A show can be asked for by season, also one that is here already. The page shows how far each download is.
  With more than one Radarr, Sonarr or Lidarr, whoever asks chooses which one, for example one for 4K.
  Under **Users → Requests** you can let someone's requests for movies and shows be added at once (music always waits for you), with a quality you choose, and set how many they may make in a month. What they ask of an instance other than your main one still waits for you.
- **Messages on a phone:** on the Requests page or their Account page, someone can have a message sent to their device when their request is ready or declined, a problem they reported is solved, a show or artist they follow has a new episode or album, or something they are watching is about to be deleted, also while RnHuntarr is closed. As an admin you can get one for each new request and report.
  **Choose messages** there says which of these someone wants, and during which hours they wait.
  This needs an HTTPS address. On an iPhone or iPad, first add RnHuntarr to the Home Screen and open it from there.
- **Problems:** anyone can report bad subtitles, bad sound or a broken file on a movie's or album's page, beside an episode, or in a song's ⋮ menu. **My Media → Problems** lists them with a link to the files; write back if you need to know more, or mark one as solved, and they hear of it. **Get another release** deletes the file, keeps Sonarr or Radarr from taking the same release again, and searches for another.
- **Configuration → Users** shows when everyone was last here, and what they are watching now.
- **Age limit:** for a child's account, set the highest age under **Users**. Movies and shows above it can't be found, played, downloaded or asked for,
  and neither can those without an age rating in Sonarr or Radarr. Music isn't limited. Other accounts see the whole library.
  To allow or hide one title whatever its rating, use the age button on its page in My Media.
- **Screen time:** under **Users**, set how many minutes of video an account may watch a day, and a bedtime. The player shows what is left and stops when it's over. Such an account can't download videos. Music isn't limited.
- **Weekends:** tick **Different at the weekend** for other minutes on Saturday and Sunday, and a later bedtime on Friday and Saturday night.
- **What a child watched:** **History** beside an account with an age limit or screen time. The account's own history page says that you can see it.
  When it's over, **Ask for more** sends you a message. Give 15 or 30 minutes right from the message (iPhones and iPads show no buttons), or 15, 30 or 60 under **Users**, for that day only. They can also ask in the last 5 minutes, before the video stops.
- **Your colour and picture:** pick them on the Account page. They show beside your name, so others see at a glance who it is.
- **Larger text:** **Text size** on the Account page, for the device you are on.
- **Your data:** **Download** on the Account page gives your history, thumbs, lists, playlists and liked songs as one file. **Read in a file** adds them, here or on another RnHuntarr.
- **Without a trace** on the Account page: what plays in that browser isn't kept, for 12 hours. Accounts with an age limit or screen time don't have it.
- **Switch account:** on a shared tablet or TV, change to another account from the bottom of the side panel, without signing out. Add each one there once, with its password. An admin's account always asks for the password, and so does leaving a child's account (one with an age limit or screen time). Anyone who uses the device can open the others. Signing out signs out all of them.
- **PIN:** set one on the Account page, and nobody can switch to your account on a shared device without it. After five wrong tries it takes your password. An admin's account already asks for the password when someone else switches to it.
- **Shared by everyone:** three video conversions at once, your upload speed, and the OpenSubtitles.com daily allowance.
- Removing someone also deletes their likes, playlists and progress.
- For people outside your home, set up a [reverse proxy](installation.md#reverse-proxy) with HTTPS.

## A lost password or phone

- **Your phone:** after your password, choose **Use a recovery code**. Then turn two-factor off on the Account page, or set it up again.
- **Someone else's:** an admin resets the password or turns off two-factor on the Users page.
- **The first account's:** start the container once with `RESET_AUTH=true`, then take it out again. Setup runs again and makes
  a new first account. Everything else is kept, other accounts too.

## How your data is protected

- API keys and tokens are stored but never sent back to the browser, and never logged.
- Sign-in attempts are limited to five a minute for each address.
- The container never runs as root.
