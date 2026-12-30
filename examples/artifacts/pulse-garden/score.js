// 0 is a rest. Each other number selects one pitch, starting at 1.
// The two rows below are original material. No imported samples are required.
const tracks = [
  {
    id: 'roots', title: 'Roots', tone: 'sine',
    pitches: ['D2', 'A2', 'C3', 'E3', 'G3'],
    notes: [1, 0, 0, 2, 0, 0, 4, 0, 3, 0, 0, 5, 0, 2, 0, 0],
  },
  {
    id: 'petals', title: 'Petals', tone: 'triangle',
    pitches: ['A3', 'D4', 'E4', 'G4', 'C5'],
    notes: [0, 3, 4, 0, 2, 5, 0, 1, 0, 2, 0, 0, 4, 0, 3, 1],
  },
];
