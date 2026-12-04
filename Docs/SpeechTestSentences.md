# Speech-to-text test sentences

Read these in order, one recording each, at a normal speaking pace. Tap stop straight after the
last word. The same list for every recogniser lets the log be scored word by word (how many words
were wrong, missing or added) and the times compared by length.

Before each recogniser's run: restart the phone and let it cool down. A warm phone ran Whisper
2–3× slower on 2026-12-04.

## Short (about 1–2 s)

1. Hello Emma.
2. Testing one.
3. I'm hungry.
4. Let's play a game.

## Medium (about 3–5 s)

5. What is your favourite food?
6. Can we play bubble pop together?
7. Do you want to throw the beach ball with me?

## Long (about 8–10 s)

8. Today I went to the park with my dog, and we played on the swings for a long time.
9. My favourite colours are blue and green, and I like eating apples, bananas and strawberries.

## Very long (about 13–15 s)

10. Once upon a time, a fluffy rabbit lived in a big forest. She liked to jump over logs, eat
    crunchy carrots, and play hide and seek with all of her friends.

## Casual (say these quickly and loosely, the way you'd really talk)

11. Hey, what are you doing?
12. Ugh, I don't wanna go to bed yet.
13. Yeah, that was so cool, can we do it again?
14. Wait, hold on, I gotta get my shoes.
15. Nah, I'm good, thanks.

## What each sentence checks

- 1–4: first words (where the streaming Zipformer struggled) and a name.
- 5–7: everyday questions a child might ask her; game names from the app.
- 8–10: speed on long recordings, lists and commas, and whether anything repeats or drops at the end.
- 11–15: quick, relaxed speech closer to how children really talk ("wanna", "gotta", "nah"). The
  Zipformers were trained on audiobooks read aloud, so these show how far they fall behind on
  casual speech. Count "wanna"/"want to" and "gotta"/"got to" as both correct.
