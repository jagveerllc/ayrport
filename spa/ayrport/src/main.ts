import { startLanguage } from '@jagveerllc/platform/i18n';
import { startApp } from '@jagveerllc/platform/start';
import { useGraphicsKey } from './app/core/graphics-navigation';
import type { Settings } from './app/core/instance';

void startApp<Settings>(async ({ customization, settings }) => {
  useGraphicsKey(customization.navigation);
  await startLanguage(customization, {
    de: () => import('./locale/messages.de.json'),
    es: () => import('./locale/messages.es.json'),
    fr: () => import('./locale/messages.fr.json'),
  });
  return (await import('./app/app.options')).appOptions(settings);
});
