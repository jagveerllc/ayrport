const button = document.querySelector<HTMLButtonElement>('button')!;
button.addEventListener('click', async () => {
  const { tide } = await import('./tide.ts');
  button.textContent = tide(document.body.toggleAttribute('data-dawn'));
});
