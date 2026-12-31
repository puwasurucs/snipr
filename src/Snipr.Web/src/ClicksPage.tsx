import Accordion from '@mui/material/Accordion';
import AccordionDetails from '@mui/material/AccordionDetails';
import AccordionSummary from '@mui/material/AccordionSummary';
import Button from '@mui/material/Button';
import LinearProgress from '@mui/material/LinearProgress';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import SvgIcon from '@mui/material/SvgIcon';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { BarChart } from '@mui/x-charts/BarChart';
import { type ReactNode, useEffect, useState } from 'react';
import { getStats } from './api';
import { codeFrom, type Day, everyDay } from './clicks';
import { publicHost } from './publicHost';
import { m3 } from './theme';

const dayFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'long', timeZone: 'UTC' });
const shortDayFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });

type CardProps = { title: string; text: ReactNode; action?: ReactNode; children?: ReactNode };

export default function ClicksPage() {
  const code = codeFrom(new URLSearchParams(window.location.search).get('code') ?? '');

  return (
    <Stack useFlexGap spacing={2} sx={{ py: 4 }}>
      <title>Clicks – Snipr</title>
      {/* A plain GET form: the browser puts the code in the address, so the result can be shared or reloaded. */}
      <Paper component="form" action="/clicks" sx={{ p: { xs: 2, sm: 3 }, pt: { xs: 3 } }}>
        <Stack
          direction={{ xs: 'column', sm: 'row' }}
          spacing={2}
          sx={{ alignItems: { xs: 'flex-start', sm: 'center' } }}
        >
          <TextField
            name="code"
            label="Short link or its ending"
            defaultValue={code}
            fullWidth
            slotProps={{ htmlInput: { autoCapitalize: 'none', autoComplete: 'off', spellCheck: false } }}
          />
          <Button type="submit" size="large" sx={{ flexShrink: 0 }}>
            See clicks
          </Button>
        </Stack>
      </Paper>
      {code ? (
        <Clicks code={code} />
      ) : (
        <Card
          title="See how often a link is used"
          text="Enter a short link to see its clicks for each of the last 30 days."
        />
      )}
    </Stack>
  );
}

function Clicks({ code }: { code: string }) {
  const [result, setResult] = useState<Awaited<ReturnType<typeof getStats>> & { loadedAt: Date }>();
  const [isLoading, setIsLoading] = useState(true);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    void getStats(code, controller.signal).then((next) => {
      if (!controller.signal.aborted) {
        setResult({ ...next, loadedAt: new Date() });
        setIsLoading(false);
      }
    });
    return () => controller.abort();
  }, [code, attempt]);

  if (!result) {
    return <LinearProgress aria-label="Loading clicks" />;
  }

  const days = 'stats' in result && result.stats.clicks > 0 ? everyDay(result.stats, result.loadedAt) : [];

  // One card for every outcome, so that Refresh keeps the focus and a screen reader hears what changed.
  return (
    <>
      <Card
        {...summary(code, result, days)}
        action={
          <Button
            color="secondary"
            onClick={() => {
              setIsLoading(true);
              setAttempt(attempt + 1);
            }}
          >
            {isLoading ? 'Refreshing…' : 'Refresh'}
          </Button>
        }
      >
        {days.length > 0 && <DayChart days={days} />}
      </Card>
      {days.length > 0 && <DayTable days={days} />}
    </>
  );
}

function summary(code: string, result: Awaited<ReturnType<typeof getStats>>, days: Day[]) {
  if ('problem' in result) {
    return result.problem === 'missing'
      ? { title: `No link ends in “${code}”`, text: 'Check the capitals: “Launch” and “launch” are different links.' }
      : {
          title: 'The clicks can’t be loaded right now',
          text: 'The link itself isn’t affected. Try again in a moment.',
        };
  }

  const { clicks } = result.stats;
  if (clicks === 0) {
    return {
      title: `No clicks on ${publicHost}/${code} in the last 30 days`,
      text: 'New clicks take about a minute to show up here.',
    };
  }

  return {
    title: `${publicHost}/${code}`,
    text: (
      <>
        <Typography component="strong" color="textPrimary" sx={{ fontWeight: 500 }}>
          {clicks.toLocaleString('en-GB')} {clicks === 1 ? 'click' : 'clicks'}
        </Typography>
        , {dayFormat.formatRange(days[0]!.date, days.at(-1)!.date)}
      </>
    ),
  };
}

function DayChart({ days }: { days: Day[] }) {
  return (
    <>
      <BarChart
        height={300}
        hideLegend
        borderRadius={4}
        colors={[m3.primary]}
        grid={{ horizontal: true }}
        margin={{ left: 0, right: 0 }}
        series={[{ data: days.map((day) => day.clicks), label: 'Clicks' }]}
        xAxis={[
          {
            data: days.map((day) => day.date),
            scaleType: 'band',
            categoryGapRatio: 0.15,
            valueFormatter: (date: Date, context) =>
              (context.location === 'tick' ? shortDayFormat : dayFormat).format(date),
          },
        ]}
        yAxis={[{ tickMinStep: 1, disableLine: true, disableTicks: true }]}
      />
      <Typography variant="body2" color="textSecondary">
        Days follow UTC. New clicks take about a minute to show up.
      </Typography>
    </>
  );
}

function DayTable({ days }: { days: Day[] }) {
  return (
    <Accordion disableGutters slotProps={{ heading: { component: 'h2' }, transition: { unmountOnExit: true } }}>
      <AccordionSummary
        expandIcon={
          <SvgIcon>
            <path d="M16.59 8.59 12 13.17 7.41 8.59 6 10l6 6 6-6z" />
          </SvgIcon>
        }
        sx={{ px: { xs: 2, sm: 4 } }}
      >
        Show the numbers
      </AccordionSummary>
      <AccordionDetails sx={{ px: { xs: 0, sm: 2 } }}>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Day</TableCell>
              <TableCell align="right">Clicks</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {days.toReversed().map((day) => (
              <TableRow key={day.date.getTime()}>
                <TableCell component="th" scope="row">
                  {dayFormat.format(day.date)}
                </TableCell>
                <TableCell align="right">{day.clicks.toLocaleString('en-GB')}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </AccordionDetails>
    </Accordion>
  );
}

function Card({ title, text, action, children }: CardProps) {
  return (
    <Paper component="section" sx={{ p: { xs: 2, sm: 4 }, pt: { xs: 3 } }}>
      <Stack
        direction="row"
        useFlexGap
        spacing={2}
        sx={{ flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between' }}
      >
        <div aria-live="polite">
          <Typography variant="h2" component="h1" sx={{ overflowWrap: 'anywhere' }}>
            {title}
          </Typography>
          <Typography color="textSecondary">{text}</Typography>
        </div>
        {action}
      </Stack>
      {children}
    </Paper>
  );
}
