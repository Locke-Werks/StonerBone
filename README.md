<div align="center">

<img src="assets/stonerbone.ico" width="96" alt="StonerBone">

# StonerBone

**A solitaire card game about building a stupid machine and watching it go off.**

[![release](https://img.shields.io/github/v/release/Locke-Werks/StonerBone?style=flat-square&color=d6262a)](https://github.com/Locke-Werks/StonerBone/releases)
[![license](https://img.shields.io/badge/license-GPLv3-d6262a?style=flat-square)](LICENSE)
[![platform](https://img.shields.io/badge/platform-Windows%2011-d6262a?style=flat-square)](#requirements)

</div>

---

ok so.

you know when you build a 250 card deck in a certain card game that shall not be named, and you take it into a match against the bot, and you do not care about winning, you just want to see how high the life number goes? and the bot is like "my turn" and you are like "no. it is still my turn. it has been my turn for eleven minutes. look at the number."

this is that. but there is no bot. the bot was holding me back. it is just you, a deck, Gary (a training dummy who cannot fight back and does not know he is in this game), and ten turns to make the number as big as you possibly can.

i made this for myself. i made it while extremely high. i am still extremely high. you are reading my thoughts.

## what you actually do

1. build a deck. as big as you want. every card is unlocked because grinding is a cop.
2. play cards. drag them or double click them. there is no timer. take your time. go get snacks. the cards will wait. the cards love you.
3. one card triggers another card which triggers four more cards which each gain you life which deals damage which draws cards which
4. watch the cards stack up on the side of the screen like a little tower of consequences and then drain away
5. number go up
6. number go up more
7. sometimes the number goes so up it stops being a number and becomes **∞**. this is the best moment of my life every single time it happens

ten turns. then it tells you your score and saves it and you go "ok one more" and then it is 4am.

## design philosophy (a word i learned)

- **no choosing.** cards never ask you to pick a target. the game picks. you are not here to make decisions. you made enough decisions today. you decided to get high. that was the last one.
- **no blinking.** everything slides, arcs, shakes, glows or fades. nothing just appears. text is allowed to appear because text is text.
- **shuffle is the whole game.** you play the same deck forty times and it goes different every time. this is called "variance" and it is also called "why i am still awake."
- **infinite is an achievement, not a bug.** if your deck goes infinite, the game catches it, marks it ∞, and records what turn you broke reality on. earlier turn wins. this is the leaderboard i care about.

## records

it keeps your best runs per deck. finite runs get ranked by the number. infinite runs beat all finite runs (obviously) and get ranked by how early you got there. auto-play runs count too because sometimes i want to watch it play itself while i stare at the ceiling.

saves live in `%APPDATA%\StonerBone`. if you corrupt your save somehow (how) it moves the broken file aside instead of eating it. i care about you.

## requirements

- Windows 11
- a mouse
- optional: a substance, legal where you are, consumed responsibly, i am not your dad

## building it

it is Godot 4.7.2 (the .NET one) plus C#. the rules engine is plain .NET 8 with no Godot in it so the tests run fast.

```
dotnet test -c Release
```

that runs the rules engine tests. there are a lot of them. one of them makes sure a deck that doubles forever does not set your computer on fire. it does not. i checked. twice. because i forgot i checked.

open `game/` in Godot 4.7.2 .NET to run the actual game.

the card art is fully procedural. no artists were harmed. no image models were asked to draw thirty thousand cards. it is all shaders and math and vibes.

## faq

**is this balanced?**
no. about 30 percent of random decks go infinite. that is a feature. i might fix it. i will not fix it.

**why is it called StonerBone**
i do not remember. it felt right at the time. most things did.

**can i contribute?**
sure. keep it chill. nothing that makes you choose a target.

## license

GPLv3. see [LICENSE](LICENSE). share it, change it, keep it free. that is the whole vibe.
