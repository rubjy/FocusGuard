const slider = document.getElementById('hour');
const clock = document.getElementById('clock');
const statusText = document.getElementById('status');
const sun = document.getElementById('sun');
const sky = document.getElementById('zenith');
function updateSchedule() {
  const minutes = Number(slider.value);
  const hours = Math.floor(minutes / 60);
  const time = (hours % 12 || 12) + ':' + String(minutes % 60).padStart(2, '0') + (hours < 12 ? ' AM' : ' PM');
  const blocked = minutes >= 540 && minutes < 720;
  clock.textContent = time;
  slider.setAttribute('aria-valuetext', time);
  statusText.textContent = blocked ? 'Games blocked' : 'Games allowed';
  statusText.classList.toggle('open', !blocked);
  const t = (minutes - 420) / 480;
  const x = 258 + 216 * t;
  const y = 175 - 88 * Math.sin(Math.PI * t * 0.89);
  sun.setAttribute('transform', 'translate(' + x + ' ' + y + ')');
  sky.setAttribute('stop-color', 'hsl(' + (161 + 35 * t) + ', 47%,' + (78 - 12 * t) + '%)');
}
function revealCheck() {
  if (location.hash === '#checks') document.getElementById('checks').open = true;
}
slider.addEventListener('input', updateSchedule);
window.addEventListener('hashchange', revealCheck);
document.querySelector('a[href="#checks"]').addEventListener('click', () => {
  document.getElementById('checks').open = true;
});
updateSchedule();
revealCheck();
