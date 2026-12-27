import http from 'k6/http';
import { check } from 'k6';

const RATE = Number(__ENV.RATE || 300);
const DURATION = __ENV.DURATION || '30s';
const REDIRECT = 'http://host.docker.internal:5101';
const API = 'http://host.docker.internal:5102/api/links';
const LINKS = 10_000;
const TARGET = 'https://example.com/target';

const load = { executor: 'constant-arrival-rate', rate: RATE, preAllocatedVUs: 200, maxVUs: 1000 };

export const options = {
  setupTimeout: '3m',
  scenarios: {
    // The first requests pay for JIT compilation and new connections, so they are not measured.
    warmup: { ...load, duration: '10s', gracefulStop: '0s' },
    measure: { ...load, duration: DURATION, startTime: '10s' },
  },
  thresholds: {
    'http_req_duration{scenario:measure}': ['p(95)<50'],
    'checks{scenario:measure}': ['rate>0.999'],
    'http_reqs{scenario:measure}': [],
    'dropped_iterations{scenario:measure}': ['count==0'],
  },
  summaryTrendStats: ['med', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  // Batches are created in order, so the last link exists only once setup got to the end. Repeating it would load
  // the database just before the measurement.
  if (http.get(`${REDIRECT}/load-${LINKS}`, { redirects: 0 }).status === 302) {
    return;
  }

  const headers = { 'Content-Type': 'application/json' };
  for (let first = 1; first <= LINKS; first += 20) {
    const responses = http.batch(
      Array.from({ length: Math.min(20, LINKS - first + 1) }, (_, i) => [
        'POST',
        API,
        JSON.stringify({ url: TARGET, alias: `load-${first + i}` }),
        { headers },
      ]));
    const failed = responses.find((response) => response.status !== 201 && response.status !== 409);
    if (failed) {
      throw new Error(`Could not create links: ${failed.status}. Was Snipr started with LoadTest=true?`);
    }
  }
}

export default function () {
  const unknown = Math.random() < 0.01;
  // Raising the count to a random power makes a link's popularity fall roughly as 1/rank, so a few get most of the clicks.
  const code = unknown ? `none-${Math.floor(Math.random() * 1e9)}` : `load-${Math.floor(LINKS ** Math.random())}`;

  const response = http.get(`${REDIRECT}/${code}`, { redirects: 0, tags: { name: '/{code}' } });

  check(response, {
    'status and target are right': (r) =>
      unknown ? r.status === 404 : r.status === 302 && r.headers.Location === TARGET,
  });
}
