// The seventeen fictional personas of src/adapters/azure/seed/demo-personas.json, as the scenarios name them
// (src/docs/demo/scenarios.md, "The personas").
//
// A local run signs the browser in with the development persona the server offers for the person
// (appsettings.Development.json, Product:WebApp:DevelopmentPersonas): demo-<name> for all seventeen, as the sign-in page
// lists them (product review, fix round 1). The API checks use the same logins. On a Demo install the
// persona switch takes the bare name, both in the page (product.demoPersona) and in the X-Product-Demo-Persona header.
import { env } from './env';

export const PERSONAS = {
  laura: { name: 'Laura Bennett', role: 'Requester' },
  emily: { name: 'Emily Carter', role: 'Maker' },
  sarah: { name: 'Sarah Mitchell', role: 'Application owner' },
  kevin: { name: 'Kevin Shaw', role: 'Data owner' },
  rachel: { name: 'Rachel Foster', role: 'Architect' },
  greg: { name: 'Greg Wilson', role: 'Change manager' },
  brian: { name: 'Brian Cooper', role: 'Change board' },
  marcus: { name: 'Marcus Reed', role: 'Architect and change board' },
  jason: { name: 'Jason Brooks', role: 'PMO' },
  daniel: { name: 'Daniel Ross', role: 'AI lead' },
  nicole: { name: 'Nicole Adams', role: 'Security reviewer' },
  mike: { name: 'Mike Donovan', role: 'Platform admin' },
  ryan: { name: 'Ryan Sullivan', role: 'Configuration admin' },
  chris: { name: 'Chris Walker', role: 'Configuration admin' },
  amanda: { name: 'Amanda Price', role: 'Auditor' },
  tyler: { name: 'Tyler Grant', role: 'Reader' },
  jennifer: { name: 'Jennifer Hughes', role: 'Data governance lead' },
} as const;

export type Persona = keyof typeof PERSONAS;

// The web app keeps the chosen persona for the tab under these keys (ui/harness/src/auth/devAuth.ts and
// ui/harness/src/app/demoPersona.ts). The fixture writes the same key before the page's scripts run.
export const DEV_PERSONA_KEY = 'product.devPersona';
export const DEMO_PERSONA_KEY = 'product.demoPersona';
export const personaKey = () => (env.mode === 'dev' ? DEV_PERSONA_KEY : DEMO_PERSONA_KEY);

// The value the page stores: the development persona's name on a local run, the bare name on a Demo install.
export function browserLogin(persona: Persona): string {
  return env.mode === 'dev' ? `demo-${persona}` : persona;
}

export const displayName = (persona: Persona) => PERSONAS[persona].name;
