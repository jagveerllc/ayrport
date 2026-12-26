// SPDX-License-Identifier: Apache-2.0
// Each scene has one local mix. Seeking it keeps the voice, score and surf in sync.
globalThis.StoryAudio = {
  mount({ onEnded, onError }) {
    // Keep the same element across chapters so a Listen gesture can unlock playback.
    const audio = new Audio();
    audio.preload = 'none';
    audio.preservesPitch = true;
    let source;
    let attempt = 0;
    let playing = false;

    function pause() {
      attempt++;
      playing = false;
      audio.pause();
    }

    function stop() {
      pause();
      if (source) {
        source = undefined;
        audio.removeAttribute('src');
        audio.load();
      }
    }

    audio.onended = () => {
      if (!playing || !audio.ended) return;
      playing = false;
      onEnded();
    };
    audio.onerror = () => {
      // A failure before playback starts is already reported by the play promise.
      if (!playing || !audio.error) return;
      playing = false;
      onError(audio.error);
    };

    function setRate(rate) {
      audio.defaultPlaybackRate = rate;
      audio.playbackRate = rate;
    }

    return {
      async play(scene, offsetSeconds = 0, rate = 1) {
        pause();
        const id = attempt;
        if (!scene.audio) throw new Error('No narration for this scene.');
        if (source !== scene.audio || audio.error) {
          source = scene.audio;
          audio.src = source;
        }
        setRate(rate);
        audio.currentTime = offsetSeconds;
        try {
          await audio.play();
          if (id === attempt) playing = true;
        } catch (error) {
          // Changing chapters while loading can abort the previous play request.
          if (id === attempt) throw error;
        }
      },
      pause,
      stop,
      setRate,
      getTime: () => audio.currentTime,
      destroy() {
        stop();
        audio.onended = audio.onerror = null;
      },
    };
  },
};
