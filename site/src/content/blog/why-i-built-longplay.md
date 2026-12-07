---
title: "Why I Built Longplay: Digitizing 80+ Family VHS Tapes With My Dad"
description: "How a winter project transferring decades of family tapes turned into an open, zero-lock-in home video library."
pubDate: 2026-12-01
author: "Austen"
readingTime: "4 min read"
tags: ["Story", "VHS", "Portability"]
---

This winter, my dad and I took on a project we had been putting off for years: digitizing our family's magnetic video tapes before they faded for good. We had more than 80 VHS tapes sitting in boxes, holding decades of holidays, birthdays, road trips, and ordinary afternoons.

We looked at mail-in services like LegacyBox early on. Even if we had paid to ship 80+ tapes off to a digitization company, we still would have needed a good way to organize and watch everything once the files came back. We had no interest in paying for a proprietary cloud library subscription or handing over physical control of our family archive. Doing it ourselves turned out to be far cheaper, even counting the three hours I spent putting together our own capture app.

## Step one: getting the tapes off the VCR

It started with a cheap USB EasyCAP capture card and a small custom app I built for our machine. Once we had driver support working, a live preview, and an auto-stop feature so we did not have to babysit every tape for four hours, the capture side clicked into place.

Then the real problem showed up.

Once hundreds of hours of home movies were sitting on a hard drive, we had nowhere good to watch, search, and organize them. Nothing out there felt right for family tapes:

- **Plex and Jellyfin** are built for movies and TV shows with posters, seasons, and cast lists. A four-hour home tape from 1998 does not fit that mold.
- **Google Photos and iCloud** are built for short phone clips that do not need titles, descriptions, or chapter markers.

Old VHS tapes are not a folder of thirty-second clips. They are four hours long, packed with a dozen different events on one cassette, and half the fun is watching them at their original length. You want to sit down, put on a tape, and still be able to search for a person, a date, or a specific event and jump straight to that chapter.

## Building a digital version of the VHS shelf

So I made **Longplay**.

I wanted something that felt like the shelf you already had for your physical VHS tapes: handwritten spines, chronological dates, and simple deck controls that respect the nostalgia of watching the whole tape.

At the same time, I did not want to invent a new format or lock our family into yet another app. Longplay is a simple, capable library around the open digital video formats that already exist. It lets you add titles, descriptions, dates, chapters, moments, tags, and favorite frames right inside standard **MKV** files, while keeping a plain **SQLite** database beside them for albums and fast search.

Our entire collection now lives on a single 1 TB drive. We used Longplay to trim dead air and merge split recordings so each tape has a clean digital twin. We can search for events, people, or dates in seconds, and we do not pay a dime in monthly cloud fees.

## Built to outlast itself

I picked established technology for Longplay so the app itself should hold up for a long time. More importantly, I do not have to worry if the app disappears in twenty years. Because the MKV files themselves are the source of truth, and the album catalog is a standard SQLite file, future me or the next generation can open the videos in any player, or build a "Longplay 2.0" viewer with whatever tools exist decades from now.

Software is a lot easier to build with AI than it used to be, though it still took me several months of working with AI tools every single day to get Longplay to a place I genuinely liked. I hope others can fork the project and save themselves some tokens, or simply download it and put together a Longplay drive of their own family memories.

Cheers,

Austen
