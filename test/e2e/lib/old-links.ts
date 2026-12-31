const id = '11111111-1111-4111-8111-111111111111';

/** Addresses from when every kind of title had pages of its own, by where they lead now. */
export const oldLinks = {
  '/artifacts': ['/works', '/works?following=true', `/works/${id}`, `/explore?work=${id}`],
  '/artifacts?category=game': ['/games', '/games?q=moon', `/games/moon--${id}`, `/games/${id}/play?room=ABC`],
  '/artifacts?category=story': ['/stories', `/stories/${id}`, `/stories/${id}/read`, `/explore?story=${id}&scene=2`],
  '/artifacts?category=poem': ['/poetry', `/poetry/${id}`],
  '/artifacts?category=illustration': ['/graphics', `/graphics/${id}`, '/images', `/images/${id}`],
  '/artifacts?category=music': ['/music', `/music/${id}`],
};
